using System.Diagnostics;
using System.Numerics;
using BiliVision.Core.Models;
using BiliVision.Core.Settings;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.Text;

namespace BiliVision.Controls;

/// <summary>
/// High-performance pooled danmaku renderer using GPU-composited Composition animations,
/// amortized per-frame spawn budgeting, zero-visibility-toggle pooling, and smooth clock tracking.
/// </summary>
public sealed partial class DanmakuCanvas : Canvas
{
    private const int MaxSpawnsPerTick = 4;
    private const int MaxActiveDanmaku = 110;

    private readonly List<DanmakuItem> _items = [];
    private readonly Stack<DanmakuVisual> _pool = new();
    private readonly List<ActiveDanmaku> _active = [];
    private readonly HashSet<long> _emittedIds = [];
    private readonly Dictionary<uint, SolidColorBrush> _brushCache = [];
    private readonly RectangleGeometry _clipGeometry = new();

    private struct ScrollLaneState
    {
        public double StartTimeMs;
        public double DurationMs;
        public double TextWidth;
        public double SpeedPxPerMs;
        public double StartX;
    }

    private ScrollLaneState[] _scrollLanes = new ScrollLaneState[32];
    private double[] _topLaneAvailableAtMs = new double[16];
    private double[] _bottomLaneAvailableAtMs = new double[16];

    private readonly DispatcherQueueTimer _tickTimer;
    private Compositor? _compositor;
    private LinearEasingFunction? _linearEase;

    private int _nextCursor;
    private double _currentTimeMs;
    private double _lastCanvasWidth;
    private double _playbackSpeed = 1.0;
    private long _lastClockTs;
    private bool _isPlaying;
    private bool _isEnabled = true;
    private double _opacity = 0.90;
    private int _fontSize = 24;
    private double _areaFraction = 0.50;
    private double _speedFactor = 1.0;
    private DanmakuStrokeStyle _strokeStyle = DanmakuStrokeStyle.Outline;
    private string _fontFamilyName = "Microsoft YaHei UI";
    private FontFamily _fontFamily = new("Microsoft YaHei UI");
    private FontWeight _fontWeight = FontWeights.Bold;

    private static readonly SolidColorBrush OutlineBrush = new(Color.FromArgb(230, 0, 0, 0));

    private sealed class DanmakuVisual
    {
        public required Grid Root;
        public required Visual CompVisual;
        public required TextBlock[] Outlines;
        public required TextBlock ForegroundText;
        public int StyledFontSize = -1;
        public string? StyledFontFamily;
        public ushort StyledFontWeight;
        public DanmakuStrokeStyle StyledStroke = (DanmakuStrokeStyle)(-1);
    }

    private sealed class ActiveDanmaku
    {
        public required DanmakuItem Item;
        public required DanmakuVisual Visual;
        public required double TextWidth;
        public required double DurationMs;
        public required double StartTimeMs;
        public int Lane;
        public float StartX;
        public float EndX;
        public bool IsFixed => Item.Mode is 4 or 5;
    }

    private double GetLaneHeight() => Math.Ceiling(_fontSize * 1.65 + 4);

    public DanmakuCanvas()
    {
        IsHitTestVisible = false;
        Clip = _clipGeometry;

        _tickTimer = DispatcherQueue.CreateTimer();
        _tickTimer.Interval = TimeSpan.FromMilliseconds(16);
        _tickTimer.IsRepeating = true;
        _tickTimer.Tick += OnTick;

        Loaded += (_, _) =>
        {
            EnsureCompositor();
            _lastClockTs = Stopwatch.GetTimestamp();
            _tickTimer.Start();
        };
        Unloaded += (_, _) => _tickTimer.Stop();
        SizeChanged += OnCanvasSizeChanged;
    }

    private void EnsureCompositor()
    {
        if (_compositor is not null) return;
        _compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _linearEase = _compositor.CreateLinearEasingFunction();
    }

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = Math.Max(0, e.NewSize.Width);
        double h = Math.Max(0, e.NewSize.Height);
        _clipGeometry.Rect = new Windows.Foundation.Rect(0, 0, w, h);

        if (w <= 10 || _active.Count == 0)
        {
            _lastCanvasWidth = w;
            return;
        }

        bool widthChanged = Math.Abs(w - _lastCanvasWidth) > 1.0;
        _lastCanvasWidth = w;
        double lineH = GetLaneHeight();

        AdvanceClock();
        foreach (var act in _active)
        {
            if (act.IsFixed)
            {
                if (widthChanged)
                {
                    float x = (float)Math.Max(0, (w - act.TextWidth) * 0.5);
                    act.Visual.CompVisual.Properties.InsertVector3("Translation", new Vector3(x, 0f, 0f));
                }
                if (act.Item.Mode == 4)
                {
                    SetTop(act.Visual.Root, Math.Max(0, h - 14 - (act.Lane + 1) * lineH));
                }
            }
            else if (widthChanged)
            {
                act.StartX = (float)w;
                act.EndX = -(float)(act.TextWidth + 20);
                SyncScrollVisualAnimation(act);
            }
        }
    }

    public void ApplySettings(AppSettings s, bool suppress=false)
    {
        bool speedChanged = Math.Abs(_speedFactor - Math.Clamp(s.DanmakuSpeed, 0.5, 2.0)) > 0.001;
        _isEnabled = !suppress && s.DanmakuEnabled;
        _opacity = Math.Clamp(s.DanmakuOpacity, 0.1, 1.0);
        _fontSize = AppSettings.NormalizeDanmakuFontSize(s.DanmakuFontSize);
        _areaFraction = Math.Clamp(s.DanmakuArea, 0.2, 1.0);
        _speedFactor = Math.Clamp(s.DanmakuSpeed, 0.5, 2.0);
        _strokeStyle = s.DanmakuStroke;
        if (!string.Equals(_fontFamilyName, s.DanmakuFontFamily, StringComparison.Ordinal))
        {
            _fontFamilyName = string.IsNullOrWhiteSpace(s.DanmakuFontFamily) ? "Microsoft YaHei UI" : s.DanmakuFontFamily;
            _fontFamily = new FontFamily(_fontFamilyName);
        }
        _fontWeight = s.DanmakuBold ? FontWeights.Bold : FontWeights.Normal;

        Opacity = _opacity;
        Visibility = _isEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!_isEnabled)
        {
            ClearActive();
            return;
        }

        AdvanceClock();
        double lineH = GetLaneHeight();
        double w = ActualWidth;
        double newScrollDuration = 7500.0 / _speedFactor;

        for (int i = 0; i < _active.Count; i++)
        {
            var act = _active[i];
            ApplyStyleToVisual(act.Visual, act.Item);
            if (!act.IsFixed && speedChanged)
            {
                double progress = Math.Clamp((_currentTimeMs - act.StartTimeMs) / act.DurationMs, 0, 1);
                var updated = new ActiveDanmaku
                {
                    Item = act.Item,
                    Visual = act.Visual,
                    TextWidth = act.TextWidth,
                    DurationMs = newScrollDuration,
                    StartTimeMs = _currentTimeMs - progress * newScrollDuration,
                    Lane = act.Lane,
                    StartX = act.StartX,
                    EndX = act.EndX
                };
                _active[i] = updated;
                if (updated.Lane >= 0 && updated.Lane < _scrollLanes.Length)
                {
                    _scrollLanes[updated.Lane].DurationMs = newScrollDuration;
                    _scrollLanes[updated.Lane].StartTimeMs = updated.StartTimeMs;
                    _scrollLanes[updated.Lane].SpeedPxPerMs = (updated.StartX + updated.TextWidth) / newScrollDuration;
                }
                SyncScrollVisualAnimation(updated);
            }
            else if (act.IsFixed && w > 10)
            {
                act.Visual.ForegroundText.Measure(new Windows.Foundation.Size(double.PositiveInfinity, lineH));
                float x = (float)Math.Max(0, (w - Math.Max(32, Math.Ceiling(act.Visual.ForegroundText.DesiredSize.Width) + 6)) * 0.5);
                act.Visual.CompVisual.Properties.InsertVector3("Translation", new Vector3(x, 0f, 0f));
            }
        }
    }

    public void SetPlaybackSpeed(double speed)
    {
        double clamped = Math.Clamp(speed, 0.25, 4.0);
        if (Math.Abs(_playbackSpeed - clamped) < 0.001) return;
        AdvanceClock();
        _playbackSpeed = clamped;
        RefreshAllScrollAnimations();
    }

    public void ClearAll()
    {
        _items.Clear();
        _emittedIds.Clear();
        _nextCursor = 0;
        ClearActive();
    }

    public void AddSegmentItems(IEnumerable<DanmakuItem> newItems)
    {
        bool added = false;
        foreach (var item in newItems)
        {
            if (_emittedIds.Add(item.Id))
            {
                _items.Add(item);
                added = true;
            }
        }
        if (added)
        {
            _items.Sort(static (a, b) => a.ProgressMs.CompareTo(b.ProgressMs));
            ResetCursorTo(_currentTimeMs);
        }
    }

    public void UpdatePlaybackState(double positionSeconds, bool isPlaying)
    {
        AdvanceClock();

        double posMs = Math.Max(0, positionSeconds * 1000.0);
        double drift = posMs - _currentTimeMs;
        bool playStateChanged = isPlaying != _isPlaying;

        if (Math.Abs(drift) > 2000.0)
        {
            // Genuine seek / jump: clear active items and resync cursor cleanly
            ClearActive();
            _currentTimeMs = posMs;
            ResetCursorTo(posMs);
        }
        else if (Math.Abs(drift) > 120.0)
        {
            // Gently converge clock for upcoming spawns WITHOUT stopping or restarting
            // already-flying GPU Composition animations (eliminates mid-flight micro-stutters).
            _currentTimeMs += drift * 0.25;
        }

        _isPlaying = isPlaying;
        _lastClockTs = Stopwatch.GetTimestamp();

        if (playStateChanged)
            RefreshAllScrollAnimations();
    }

    private void AdvanceClock()
    {
        long now = Stopwatch.GetTimestamp();
        if (_isPlaying && _lastClockTs > 0)
        {
            double wallMs = (now - _lastClockTs) * 1000.0 / Stopwatch.Frequency;
            if (wallMs > 0 && wallMs < 2000)
                _currentTimeMs += wallMs * _playbackSpeed;
        }
        _lastClockTs = now;
    }

    private void ResetCursorTo(double posMs)
    {
        int lo = 0, hi = _items.Count;
        double threshold = Math.Max(0, posMs - 400);
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_items[mid].ProgressMs < threshold) lo = mid + 1;
            else hi = mid;
        }
        _nextCursor = lo;
    }

    private void ClearActive()
    {
        foreach (var act in _active)
        {
            RecycleVisual(act.Visual);
        }
        _active.Clear();
        Array.Clear(_scrollLanes);
        Array.Clear(_topLaneAvailableAtMs);
        Array.Clear(_bottomLaneAvailableAtMs);
    }

    private void RecycleVisual(DanmakuVisual vis)
    {
        vis.CompVisual.StopAnimation("Translation.X");
        // Hide via GPU Composition Opacity + off-screen translation instead of Visibility.Collapsed
        // so recycling never triggers a full Canvas XAML layout invalidation pass.
        vis.CompVisual.Opacity = 0f;
        vis.CompVisual.Properties.InsertVector3("Translation", new Vector3(-10000f, 0f, 0f));
        _pool.Push(vis);
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (!_isEnabled || !_isPlaying || ActualWidth <= 10 || ActualHeight <= 10) return;

        AdvanceClock();

        // Amortize dense bursts ("前方高能") across 16ms frames so UI & GPU commit never hitch.
        int spawnedThisTick = 0;
        while (_nextCursor < _items.Count && spawnedThisTick < MaxSpawnsPerTick)
        {
            var item = _items[_nextCursor];
            if (item.ProgressMs > _currentTimeMs + 80) break;
            _nextCursor++;
            if (_currentTimeMs - item.ProgressMs <= 1400)
            {
                if (TrySpawn(item))
                    spawnedThisTick++;
            }
        }

        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var act = _active[i];
            double elapsed = _currentTimeMs - act.StartTimeMs;
            if (elapsed > act.DurationMs + 120 || elapsed < -500)
            {
                RecycleVisual(act.Visual);
                _active.RemoveAt(i);
            }
        }
    }

    private bool TrySpawn(DanmakuItem item)
    {
        if (_active.Count >= MaxActiveDanmaku) return false;
        EnsureCompositor();

        double lineH = GetLaneHeight();
        int maxLanes = Math.Max(1, (int)Math.Floor((ActualHeight * _areaFraction) / lineH));
        if (maxLanes > _scrollLanes.Length)
            Array.Resize(ref _scrollLanes, maxLanes);
        if (maxLanes > _topLaneAvailableAtMs.Length)
            Array.Resize(ref _topLaneAvailableAtMs, maxLanes);
        if (maxLanes > _bottomLaneAvailableAtMs.Length)
            Array.Resize(ref _bottomLaneAvailableAtMs, maxLanes);

        double baseDurationMs = 7500.0 / _speedFactor;
        var vis = RentVisual(item);
        // Measure only the foreground TextBlock (5x faster than measuring the full outline Grid)
        vis.ForegroundText.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double textW = Math.Max(32, Math.Ceiling(vis.ForegroundText.DesiredSize.Width) + 6);

        if (item.Mode == 5)
        {
            int lane = ClaimFixedLane(_topLaneAvailableAtMs, maxLanes);
            if (lane < 0) { RecycleVisual(vis); return false; }
            SpawnFixed(item, vis, 4 + lane * lineH, textW, lane);
            return true;
        }

        if (item.Mode == 4)
        {
            int lane = ClaimFixedLane(_bottomLaneAvailableAtMs, maxLanes);
            if (lane < 0) { RecycleVisual(vis); return false; }
            SpawnFixed(item, vis, Math.Max(0, ActualHeight - 14 - (lane + 1) * lineH), textW, lane);
            return true;
        }

        double w = ActualWidth;
        double speedNew = (w + textW) / baseDurationMs;
        int scrollLane = -1;

        // Pass 1: find a scroll lane with zero horizontal catch-up overlap AND no active top-fixed danmaku
        for (int l = 0; l < maxLanes; l++)
        {
            if (_topLaneAvailableAtMs[l] <= _currentTimeMs && CanPlaceInScrollLane(in _scrollLanes[l], _currentTimeMs, w, speedNew))
            {
                scrollLane = l;
                break;
            }
        }
        // Pass 2: allow lanes sharing height with top-fixed if all clean lanes are full
        if (scrollLane < 0)
        {
            for (int l = 0; l < maxLanes; l++)
            {
                if (CanPlaceInScrollLane(in _scrollLanes[l], _currentTimeMs, w, speedNew))
                {
                    scrollLane = l;
                    break;
                }
            }
        }
        if (scrollLane < 0) { RecycleVisual(vis); return false; }

        _scrollLanes[scrollLane] = new ScrollLaneState
        {
            StartTimeMs = _currentTimeMs,
            DurationMs = baseDurationMs,
            TextWidth = textW,
            SpeedPxPerMs = speedNew,
            StartX = w
        };

        SetTop(vis.Root, 4 + scrollLane * lineH);
        var act = new ActiveDanmaku
        {
            Item = item,
            Visual = vis,
            TextWidth = textW,
            DurationMs = baseDurationMs,
            StartTimeMs = _currentTimeMs,
            Lane = scrollLane,
            StartX = (float)w,
            EndX = -(float)(textW + 20)
        };
        _active.Add(act);
        vis.CompVisual.Opacity = 1f;
        SyncScrollVisualAnimation(act);
        return true;
    }

    private static bool CanPlaceInScrollLane(in ScrollLaneState lane, double nowMs, double canvasW, double newSpeed, double minGapPx = 36.0)
    {
        if (lane.DurationMs <= 0 || nowMs >= lane.StartTimeMs + lane.DurationMs)
            return true;

        double prevElapsed = Math.Max(0, nowMs - lane.StartTimeMs);
        double prevRightNow = lane.StartX - lane.SpeedPxPerMs * prevElapsed + lane.TextWidth;
        if (prevRightNow > canvasW - minGapPx)
            return false;

        double prevExitMs = lane.StartTimeMs + lane.DurationMs;
        double newLeftAtExit = canvasW - newSpeed * (prevExitMs - nowMs);
        return newLeftAtExit >= minGapPx;
    }

    private int ClaimFixedLane(double[] lanes, int maxLanes)
    {
        int limit = Math.Min(maxLanes, lanes.Length);
        for (int l = 0; l < limit; l++)
        {
            if (lanes[l] <= _currentTimeMs)
            {
                lanes[l] = _currentTimeMs + 4000;
                return l;
            }
        }
        return -1;
    }

    private void SpawnFixed(DanmakuItem item, DanmakuVisual vis, double top, double textW, int lane)
    {
        SetTop(vis.Root, top);
        float centerX = (float)Math.Max(0, (ActualWidth - textW) * 0.5);
        vis.CompVisual.StopAnimation("Translation.X");
        vis.CompVisual.Properties.InsertVector3("Translation", new Vector3(centerX, 0f, 0f));
        vis.CompVisual.Opacity = 1f;

        _active.Add(new ActiveDanmaku
        {
            Item = item,
            Visual = vis,
            TextWidth = textW,
            DurationMs = 4000,
            StartTimeMs = _currentTimeMs,
            Lane = lane,
            StartX = centerX,
            EndX = centerX
        });
    }

    private void RefreshAllScrollAnimations()
    {
        foreach (var act in _active)
        {
            if (!act.IsFixed)
                SyncScrollVisualAnimation(act);
        }
    }

    private void SyncScrollVisualAnimation(ActiveDanmaku act)
    {
        EnsureCompositor();
        if (_compositor is null || _linearEase is null) return;

        double elapsed = Math.Clamp(_currentTimeMs - act.StartTimeMs, 0, act.DurationMs);
        float progress = (float)(elapsed / Math.Max(1.0, act.DurationMs));
        float curX = act.StartX + (act.EndX - act.StartX) * progress;

        act.Visual.CompVisual.StopAnimation("Translation.X");
        act.Visual.CompVisual.Properties.InsertVector3("Translation", new Vector3(curX, 0f, 0f));

        if (!_isPlaying || elapsed >= act.DurationMs) return;

        double remainWallMs = Math.Max(16.0, (act.DurationMs - elapsed) / Math.Max(0.1, _playbackSpeed));
        var anim = _compositor.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(0f, curX, _linearEase);
        anim.InsertKeyFrame(1f, act.EndX, _linearEase);
        anim.Duration = TimeSpan.FromMilliseconds(remainWallMs);
        act.Visual.CompVisual.StartAnimation("Translation.X", anim);
    }

    private DanmakuVisual RentVisual(DanmakuItem item)
    {
        DanmakuVisual vis;
        if (_pool.Count > 0)
        {
            vis = _pool.Pop();
        }
        else
        {
            // Let WinComp / DirectWrite GPU glyph atlas composite directly without per-item BitmapCache
            // offscreen texture reallocations (which hitch at 4K DPI during dense danmaku bursts).
            var grid = new Grid { UseLayoutRounding = false };
            ElementCompositionPreview.SetIsTranslationEnabled(grid, true);

            var outlines = new TextBlock[4];
            (double dx, double dy)[] offsets = [(-1.2, 0), (1.2, 0), (0, -1.2), (0, 1.2)];
            for (int i = 0; i < 4; i++)
            {
                var tb = new TextBlock
                {
                    TextWrapping = TextWrapping.NoWrap,
                    Foreground = OutlineBrush,
                    RenderTransform = new TranslateTransform { X = offsets[i].dx, Y = offsets[i].dy }
                };
                outlines[i] = tb;
                grid.Children.Add(tb);
            }

            var front = new TextBlock { TextWrapping = TextWrapping.NoWrap };
            grid.Children.Add(front);

            SetLeft(grid, 0);
            Children.Add(grid);

            var compVis = ElementCompositionPreview.GetElementVisual(grid);
            compVis.Opacity = 0f;
            compVis.Properties.InsertVector3("Translation", new Vector3(-10000f, 0f, 0f));

            vis = new DanmakuVisual
            {
                Root = grid,
                CompVisual = compVis,
                Outlines = outlines,
                ForegroundText = front
            };
        }

        ApplyStyleToVisual(vis, item);
        return vis;
    }

    private void ApplyStyleToVisual(DanmakuVisual vis, DanmakuItem item)
    {
        bool fontDirty =
            vis.StyledFontSize != _fontSize ||
            vis.StyledFontWeight != _fontWeight.Weight ||
            !string.Equals(vis.StyledFontFamily, _fontFamilyName, StringComparison.Ordinal);

        bool strokeDirty = vis.StyledStroke != _strokeStyle;

        int activeOutlineCount = _strokeStyle switch
        {
            DanmakuStrokeStyle.Outline => 4,
            DanmakuStrokeStyle.Shadow => 1,
            _ => 0
        };

        if (strokeDirty)
        {
            for (int i = 0; i < 4; i++)
            {
                var o = vis.Outlines[i];
                if (i < activeOutlineCount)
                {
                    o.Visibility = Visibility.Visible;
                    var tt = (TranslateTransform)o.RenderTransform;
                    if (_strokeStyle == DanmakuStrokeStyle.Outline)
                        (tt.X, tt.Y) = i switch { 0 => (-1.2, 0.0), 1 => (1.2, 0.0), 2 => (0.0, -1.2), _ => (0.0, 1.2) };
                    else
                        (tt.X, tt.Y) = (1.4, 1.4);
                }
                else
                {
                    o.Visibility = Visibility.Collapsed;
                }
            }
            vis.StyledStroke = _strokeStyle;
        }

        for (int i = 0; i < activeOutlineCount; i++)
        {
            var o = vis.Outlines[i];
            if (fontDirty || strokeDirty)
            {
                o.FontSize = _fontSize;
                o.FontFamily = _fontFamily;
                o.FontWeight = _fontWeight;
            }
            o.Text = item.Content;
        }

        if (fontDirty)
        {
            vis.ForegroundText.FontSize = _fontSize;
            vis.ForegroundText.FontFamily = _fontFamily;
            vis.ForegroundText.FontWeight = _fontWeight;
            vis.StyledFontSize = _fontSize;
            vis.StyledFontFamily = _fontFamilyName;
            vis.StyledFontWeight = _fontWeight.Weight;
        }
        vis.ForegroundText.Text = item.Content;

        if (!_brushCache.TryGetValue(item.ColorRgb, out var brush))
        {
            byte r = (byte)((item.ColorRgb >> 16) & 0xFF);
            byte g = (byte)((item.ColorRgb >> 8) & 0xFF);
            byte b = (byte)(item.ColorRgb & 0xFF);
            brush = new SolidColorBrush(Color.FromArgb(255, r, g, b));
            if (_brushCache.Count < 256)
                _brushCache[item.ColorRgb] = brush;
        }
        vis.ForegroundText.Foreground = brush;
    }
}
