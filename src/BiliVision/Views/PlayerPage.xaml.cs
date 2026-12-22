using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using BiliVision.Core;
using BiliVision.Core.Api;
using BiliVision.Core.Models;
using BiliVision.Core.Playback;
using BiliVision.Core.Settings;
using BiliVision.Interop;
using BiliVision.Models;
using BiliVision.Player;
using BiliVision.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace BiliVision.Views;

public sealed partial class PlayerPage : Page, IGamepadPlayerTarget
{
    private PlayerNavigationArgs? _navArgs;
    private VideoDetailInfo? _detail;
    private PlayUrlResult? _playResult;
    private DashVideoStream? _activeVideo;
    private DashAudioStream? _activeAudio;
    private HdrStatusSnapshot? _hdrStatus;
    private PlayerExtraInfo? _extraInfo;
    private string? _livePlayUrl;
    private SubtitleTrackInfo? _activeSubtitle;

    private readonly ObservableCollection<VideoCardDisplay> _relatedItems = [];
    private readonly ObservableCollection<VideoPageItem> _pagesItems = [];
    private readonly ObservableCollection<CommentDisplayItem> _comments = [];
    private readonly HashSet<int> _loadedDmSegments = [];
    private readonly Dictionary<string, string> _hudProps = new(StringComparer.Ordinal);
    private bool _commentsTabActive;
    private bool _commentsDrawerOpen;
    private bool _commentsLoading;
    private bool _commentsLoadedForAid;
    private int _commentSortMode = 3; // 3 = 按热度, 2 = 按时间
    private int _commentNextCursor;
    private string? _commentNextOffset;
    private bool _commentsIsEnd;
    private int _commentsTotalCount;
    private ScrollViewer? _commentsScrollViewer;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _oscTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _cursorHideTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _hudTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _heartbeatTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _osdPillTimer;

    private bool _cursorHidden;
    private Windows.Foundation.Point _lastCursorPos;
    private bool _hasLastCursorPos;
    private Windows.Foundation.Point _lastStagePointerPos;
    private bool _hasLastStagePointerPos;

    private double _currentPosSec;
    private double _durationSec;
    private bool _isPaused;
    private bool _coreIdle;
    private bool _eofReached;
    private bool _isMuted;
    private bool _isSeeking;
    private bool _updatingSeekFromEngine;
    private long _seekHoldUntilTick;
    private bool _oscVisible = true;
    private bool _theaterMode;
    private bool _hudVisible;
    private bool _loggedFirstFrame;
    private bool _syncingStyleUi = true;
    private bool _flyoutOpen;
    private bool _gamepadMenu;
    private bool _gamepadPanelMode;
    private int _gamepadOscSection; // 0 = Bottom OSC, 1 = SidePanel, 2 = Top OSC
    private long _currentOwnerMid;
    private string _currentOwnerName = string.Empty;
    private string _currentOwnerFace = string.Empty;

    public UiScaleService UiScale => UiScaleService.Current;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _stallTimer;
    private bool _gotPlaybackRestart;
    private int _stallRetries;
    private double _stallResumeSec;
    private double? _deferredSeekAfterRestartSec;
    private bool _pendingPauseAfterLoad;
    private bool _subtitlesManuallyCleared;
    private int _videoUrlTryIndex;
    private int _audioUrlTryIndex;
    private bool _windowClosingCleanupDone;
    private long _currentCid;
    private long _currentAid;
    private string _currentBvid = string.Empty;
    private CancellationTokenSource? _loadCts;
    private WindowsMfPlayer? _mfPlayer;
    private bool _usingWindowsMf;
    private bool _suppressMfDanmaku;
    private string? _mfFailure;
    private DolbyVisionConfig? _activeDvConfig;
    private string? _dvProbeUrl;

    public PlayerPage()
    {
        InitializeComponent();
        BiliVision.Controls.SmoothScrollHelper.Attach(InfoTabScroll);
        BiliVision.Controls.SmoothScrollHelper.Attach(CommentsList);
        RelatedList.ItemsSource = _relatedItems;
        PagesList.ItemsSource = _pagesItems;
        CommentsList.ItemsSource = _comments;

        var s = AppServices.Settings.Current;
        VolumeSlider.Value = s.Volume;
        SpeedBtn.Content = $"{s.PlaybackSpeed:0.##}x";
        DanmakuLayer.ApplySettings(s, _suppressMfDanmaku);
        DanmakuLayer.SetPlaybackSpeed(s.PlaybackSpeed);
        UpdateDanmakuToggleLabel();
        UpdateHdrModeButtonText();
        BuildSpeedMenu();
        BuildHdrModeMenu();
        UpdateVisionMpvVisibility();
        SyncStyleFlyoutUi();
        UiScaleService.Current.ScaleChanged += OnUiScaleChanged;
        DisplayProfileService.Current.DisplayProfileSwitched += OnDisplayProfileSwitched;

        VideoSurface.EngineCreated += OnEngineCreated;
        VideoSurface.EngineInitFailed += msg =>
        {
            PlayerErrorBar.Severity = InfoBarSeverity.Error;
            PlayerErrorBar.Message = $"播放器内核初始化失败：{msg}";
            PlayerErrorBar.IsOpen = true;
            BufferingRing.IsActive = false;
            BufferingRing.Visibility = Visibility.Collapsed;
        };

        // WinUI 3 Slider handles PointerPressed/Released internally; use handledEventsToo so dragging always works!
        SeekSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SeekSlider_PointerPressed), handledEventsToo: true);
        SeekSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(SeekSlider_PointerReleased), handledEventsToo: true);
        SeekSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(SeekSlider_PointerCaptureLost), handledEventsToo: true);

        // Track real pointer activity anywhere on the player page (including handled sliders/buttons)
        AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Page_PointerMoved), handledEventsToo: true);
        AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Page_PointerActivity), handledEventsToo: true);
        AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(Page_PointerActivity), handledEventsToo: true);
        AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(Page_PointerExited), handledEventsToo: true);

        _oscTimer = DispatcherQueue.CreateTimer();
        _oscTimer.Interval = TimeSpan.FromSeconds(3.0);
        _oscTimer.IsRepeating = false;
        _oscTimer.Tick += (_, _) =>
        {
            if (!_flyoutOpen && !_isSeeking && !_gamepadMenu && !HasOpenNonTooltipPopup())
                HideOsc();
        };

        _cursorHideTimer = DispatcherQueue.CreateTimer();
        _cursorHideTimer.Interval = TimeSpan.FromSeconds(3.0);
        _cursorHideTimer.IsRepeating = false;
        _cursorHideTimer.Tick += (_, _) => TryHideFullscreenCursor();

        _osdPillTimer = DispatcherQueue.CreateTimer();
        _osdPillTimer.Interval = TimeSpan.FromMilliseconds(1300);
        _osdPillTimer.IsRepeating = false;
        _osdPillTimer.Tick += (_, _) => HideActionOsdPill();

        _hudTimer = DispatcherQueue.CreateTimer();
        _hudTimer.Interval = TimeSpan.FromMilliseconds(500);
        _hudTimer.IsRepeating = true;
        _hudTimer.Tick += (_, _) => RefreshHudText();

        _heartbeatTimer = DispatcherQueue.CreateTimer();
        _heartbeatTimer.Interval = TimeSpan.FromSeconds(30);
        _heartbeatTimer.IsRepeating = true;
        _heartbeatTimer.Tick += (_, _) =>
        {
            if (!_isPaused && _currentAid > 0 && _currentCid > 0)
                _ = AppServices.Api.ReportHeartbeatAsync(_currentAid, _currentCid, (long)_currentPosSec);
        };

        // Watchdog: if mpv never reaches PLAYBACK_RESTART (first frame) after a load/seek, the CDN
        // connection most likely stalled (seen when resuming history at an offset) -> switch line & retry.
        _stallTimer = DispatcherQueue.CreateTimer();
        _stallTimer.Interval = TimeSpan.FromSeconds(7);
        _stallTimer.IsRepeating = false;
        _stallTimer.Tick += (_, _) =>
        {
            try { OnPlaybackStallTimeout(); }
            catch (Exception ex) { AppLog.Error("PlayerPage", "Stall watchdog failed", ex); }
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _windowClosingCleanupDone = false;
        if (App.MainWin is not null)
        {
            App.MainWin.FullscreenChanged += OnWindowFullscreenChanged;
            App.MainWin.Activated += OnWindowActivated;
            if (App.MainWin.IsFullscreen)
                ScheduleFullscreenCursorAutoHide();
        }
        UpdateVisionMpvVisibility();
        if (e.Parameter is PlayerNavigationArgs args)
        {
            _navArgs = args;
            PlayerTitleText.Text = args.Title;
            _ = LoadMediaAsync(args);
        }
        IsTabStop = true;
        Focus(FocusState.Programmatic);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.MainWin?.SetTitleFormatBadge(null);
        DetachForWindowClose()?.Dispose();
    }

    public MpvEngine? DetachForWindowClose()
    {
        if (_windowClosingCleanupDone) return null;
        _windowClosingCleanupDone = true;
        _anchor = null;
        if (App.MainWin is not null)
        {
            App.MainWin.FullscreenChanged -= OnWindowFullscreenChanged;
            App.MainWin.Activated -= OnWindowActivated;
        }
        UiScaleService.Current.ScaleChanged -= OnUiScaleChanged;
        DisplayProfileService.Current.DisplayProfileSwitched -= OnDisplayProfileSwitched;
        _loadCts?.Cancel();
        _oscTimer?.Stop();
        _cursorHideTimer?.Stop();
        SetCursorHidden(false);
        _hudTimer?.Stop();
        _heartbeatTimer?.Stop();
        _osdPillTimer?.Stop();
        _stallTimer?.Stop();
        _usingWindowsMf = false;
        try { _mfPlayer?.Dispose(); } catch { }
        _mfPlayer = null;
        DisplayInfo.SetKeepScreenOn(false);
        return VideoSurface.DetachEngineForShutdown();
    }

    private void OnEngineCreated(MpvEngine engine)
    {
        _hdrStatus = engine.InitialHdrStatus;
        engine.PropertyChanged += (name, val) =>
        {
            if (ReferenceEquals(engine, VideoSurface.Engine))
                OnMpvPropertyChanged(name, val);
        };
        engine.FileLoaded += () =>
        {
            if (ReferenceEquals(engine, VideoSurface.Engine))
                OnMpvFileLoaded(engine);
        };
        engine.PlaybackRestart += () =>
        {
            if (ReferenceEquals(engine, VideoSurface.Engine))
            {
                AppLog.Info("PlayerPage", "PlaybackRestart received");
                _gotPlaybackRestart = true;
                _stallRetries = 0;
                _stallTimer?.Stop();
                BufferingRing.IsActive = false;
                BufferingRing.Visibility = Visibility.Collapsed;
                if (PlayerErrorBar.IsOpen)
                {
                    PlayerErrorBar.IsOpen = false;
                    UpdateDanmakuSafeArea();
                }
                if (_deferredSeekAfterRestartSec is double deferredSec && deferredSec > 1.0)
                {
                    _deferredSeekAfterRestartSec = null;
                    AppLog.Info("PlayerPage", $"Applying deferred history seek -> {deferredSec:F1}s");
                    engine.SeekAbsolute(deferredSec);
                }
            }
        };
        engine.EndFile += ev =>
        {
            if (ReferenceEquals(engine, VideoSurface.Engine))
                OnMpvEndFile(ev);
        };
        engine.ExternalFileOpenFailed += url =>
        {
            if (ReferenceEquals(engine, VideoSurface.Engine))
                OnMpvExternalFileOpenFailed(engine, url);
        };
        engine.LogError += msg =>
        {
            if (ReferenceEquals(engine, VideoSurface.Engine))
            {
                PlayerErrorBar.Severity = InfoBarSeverity.Error;
                PlayerErrorBar.Message = msg;
                PlayerErrorBar.IsOpen = true;
            }
        };

        BuildSpeedMenu();
        BuildHdrModeMenu();
        _heartbeatTimer?.Start();
        ShowOsc();
    }

    private async Task LoadMediaAsync(PlayerNavigationArgs args)
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        PlayerErrorBar.IsOpen = false;
        UpdateDanmakuSafeArea();
        BufferingRing.IsActive = true;
        BufferingRing.Visibility = Visibility.Visible;
        DanmakuLayer.ClearAll();
        _loadedDmSegments.Clear();
        _loggedFirstFrame = false;
        _coreIdle = false;
        _eofReached = false;
        _pendingPauseAfterLoad = false;
        _stallRetries = 0;
        _deferredSeekAfterRestartSec = null;
        _livePlayUrl = null;
        _activeSubtitle = null;
        _subtitlesManuallyCleared = false;
        _mfFailure = null;
        _activeDvConfig = null;
        _dvProbeUrl = null;
        ResetCommentsState();

        try
        {
            if (args.LocalMfFile is string local)
            {
                DetailTitleText.Text = args.Title;
                HdrModeBtn.Content = "MF 本地";
                QualityBtn.IsEnabled = CodecBtn.IsEnabled = AudioBtn.IsEnabled = HdrModeBtn.IsEnabled = false;
                await LoadNativeMfAsync(null, local);
                return;
            }
            if (args.IsLive)
            {
                await LoadLiveRoomAsync(args, ct);
                return;
            }

            _currentBvid = args.Bvid;
            _currentAid = args.Aid;
            _currentCid = args.Cid;

            if (!string.IsNullOrWhiteSpace(args.Bvid))
            {
                _detail = await AppServices.Api.GetVideoDetailAsync(args.Bvid, ct);
                if (ct.IsCancellationRequested) return;

                _currentAid = _detail.Aid;
                if (_currentCid <= 0)
                    _currentCid = _detail.Cid > 0 ? _detail.Cid : (_detail.Pages.FirstOrDefault()?.Cid ?? 0);

                BindDetailPanel(_detail);
                _ = LoadRelatedAsync(_detail.Bvid, ct);
                if (_commentsTabActive && _currentAid > 0)
                    _ = LoadCommentsPageAsync(reset: true);
            }

            if (_currentCid > 0 || (args.IsBangumi && args.EpId is > 0))
            {
                await LoadCidStreamAsync(_currentBvid, _currentCid, args.IsBangumi, args.EpId, resumeSec: null, ct: ct);
            }
            else
            {
                throw new InvalidOperationException("未获取到有效的视频 CID");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Error("PlayerPage", "LoadMediaAsync failed", ex);
            PlayerErrorBar.Severity = InfoBarSeverity.Error;
            PlayerErrorBar.Message = $"加载失败：{ex.Message}";
            PlayerErrorBar.IsOpen = true;
            BufferingRing.IsActive = false;
            BufferingRing.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadLiveRoomAsync(PlayerNavigationArgs args, CancellationToken ct)
    {
        DetailTitleText.Text = args.Title;
        OwnerNameText.Text = args.LiveStreamer;
        _currentOwnerMid = 0;
        _currentOwnerName = args.LiveStreamer;
        _currentOwnerFace = string.Empty;
        OwnerProfileBtn.IsEnabled = false;
        OwnerSubHintText.Text = "直播间主播";
        DetailStatsText.Text = $"直播间 #{args.LiveRoomId}";
        DetailDescText.Text = "B站直播流直连播放中";
        PagesPanel.Visibility = Visibility.Collapsed;
        RelatedPanel.Visibility = Visibility.Collapsed;

        var live = await AppServices.Api.GetLivePlayUrlAsync(args.LiveRoomId, 10000, ct);
        if (ct.IsCancellationRequested) return;

        if (string.IsNullOrWhiteSpace(live.PlayUrl))
            throw new InvalidOperationException("未获取到可用的直播流地址");

        _livePlayUrl = live.PlayUrl;
        App.MainWin?.SetTitleFormatBadge("LIVE");
        QualityBtn.Content = live.QualityDescription;
        QualityFlyout.Items.Clear();
        foreach (var q in live.AvailableQualities)
        {
            var mi = new MenuFlyoutItem { Text = q.Description };
            mi.Click += async (_, _) =>
            {
                var next = await AppServices.Api.GetLivePlayUrlAsync(args.LiveRoomId, q.Qn);
                if (!string.IsNullOrWhiteSpace(next.PlayUrl))
                {
                    _livePlayUrl = next.PlayUrl;
                    QualityBtn.Content = next.QualityDescription;
                    VideoSurface.WithEngine(eng => eng.LoadSingleStream(next.PlayUrl));
                }
            };
            QualityFlyout.Items.Add(mi);
        }

        SetActiveEngineSurface(false);
        VideoSurface.WithEngine(eng => eng.LoadSingleStream(live.PlayUrl));
    }

    private async Task LoadCidStreamAsync(
        string bvid,
        long cid,
        bool isBangumi,
        long? epId,
        double? resumeSec,
        CancellationToken ct)
    {
        _currentCid = cid;
        DanmakuLayer.ClearAll();
        _loadedDmSegments.Clear();
        _activeSubtitle = null;
        _subtitlesManuallyCleared = false;

        var playTask = AppServices.Api.GetPlayUrlAsync(bvid, cid, 127, isBangumi, epId, ct);
        var infoTask = !string.IsNullOrWhiteSpace(bvid) && cid > 0
            ? AppServices.Api.GetPlayerInfoAsync(bvid, cid, ct)
            : Task.FromResult(new PlayerExtraInfo(0, 0, []));

        await Task.WhenAll(playTask, infoTask);
        if (ct.IsCancellationRequested) return;

        _playResult = playTask.Result;
        _extraInfo = infoTask.Result;
        AppLog.Info("PlayerPage", $"PlayUrl bvid={bvid} cid={cid} durMs={_playResult.DurationMs} lastPlayMs={_extraInfo.LastPlayTimeMs} videos={_playResult.VideoStreams.Count} audios={_playResult.AudioStreams.Count} dv={_playResult.HasDolbyVision}");

        // Only auto-resume when last play time is meaningful and NOT within 8s of the end (fixes DV jumping to EOF!)
        double? startAt = resumeSec;
        if (!startAt.HasValue &&
            _extraInfo.LastPlayCid == cid &&
            _extraInfo.LastPlayTimeMs > 3000 &&
            (_playResult.DurationMs <= 0 || _extraInfo.LastPlayTimeMs < _playResult.DurationMs - 8000))
        {
            startAt = _extraInfo.LastPlayTimeMs / 1000.0;
        }

        var selection = StreamSelector.SelectStreams(_playResult, AppServices.Settings.Current);
        _videoUrlTryIndex = 0;
        _audioUrlTryIndex = 0;
        ApplyStreamSelection(selection, startAt);

        BuildQualityMenu(_playResult);
        BuildCodecMenu(_playResult);
        BuildAudioMenu(_playResult);
        BuildSubtitleMenu(_extraInfo.Subtitles);

        if (cid > 0)
            _ = EnsureDanmakuSegmentAsync(1, ct);

        // Auto-launch VisionMPV TV-LED if user explicitly enabled external TV-LED handoff for Dolby Vision
        var s = AppServices.Settings.Current;
        if (s.HdrOutputMode == HdrOutputMode.DolbyVisionTvLed &&
            s.AutoLaunchVisionMpvForDv &&
            selection.Video?.IsDolbyVision == true &&
            !string.IsNullOrWhiteSpace(s.VisionMpvPath) &&
            File.Exists(s.VisionMpvPath))
        {
            LaunchInVisionMpv(selection.Video.BaseUrl, selection.Audio?.BaseUrl, PlayerTitleText.Text);
        }
    }

    private void ApplyStreamSelection(StreamSelection selection, double? startAtSec)
    {
        _activeVideo = selection.Video;
        _activeAudio = selection.Audio;
        _eofReached = false;

        if (_activeVideo is not null)
        {
            UpdateStreamBadges(_activeVideo, _activeAudio);
            if (_activeVideo.IsDolbyVision && !ShouldUseWindowsMf(_activeVideo))
                _ = ProbeDolbyVisionConfigAsync(_activeVideo);
            else
            {
                _activeDvConfig = null;
                _dvProbeUrl = null;
            }
            if (ShouldUseWindowsMf(_activeVideo))
            {
                _ = LoadNativeMfAsync(_activeVideo);
                return;
            }

            SetActiveEngineSurface(false);
            var urls = _activeVideo.AllUrls().ToList();
            string videoUrl = urls.Count > 0 ? urls[_videoUrlTryIndex % urls.Count] : _activeVideo.BaseUrl;
            string? audioUrl = CurrentAudioUrl();
            AppLog.Info("PlayerPage", $"Selected qn={_activeVideo.Qn} codecs={_activeVideo.Codecs} dv={_activeVideo.IsDolbyVision} audioId={_activeAudio?.Id} start={startAtSec?.ToString("F1") ?? "0"} line={_videoUrlTryIndex} host={HostOf(videoUrl)} audioHost={HostOf(audioUrl ?? string.Empty)}");

            VideoSurface.WithEngine(eng =>
            {
                nint hwnd = App.MainWin?.Hwnd ?? 0;
                if (hwnd != 0) _hdrStatus = HdrController.ApplyRuntime(eng, hwnd, AppServices.Settings.Current);
                eng.LoadDashStream(videoUrl, audioUrl, startAtSec);
                ArmStallWatchdog(startAtSec ?? 0);
            });
        }
        else if (_playResult is { ProgressiveUrls.Count: > 0 })
        {
            SetActiveEngineSurface(false);
            QualityBtn.Content = "默认流";
            VideoSurface.WithEngine(eng => eng.LoadSingleStream(_playResult.ProgressiveUrls[0], startAtSec));
        }
        else
        {
            throw new InvalidOperationException("该视频未返回可播放的视频流（可能需要大会员或地区受限）");
        }
    }

    private bool ShouldUseWindowsMf(DashVideoStream? video)
        => !_windowClosingCleanupDone &&
           _navArgs?.IsLive != true &&
           video is { IsDolbyVision: true } &&
           AppServices.Settings.Current.HdrOutputMode == HdrOutputMode.WindowsMediaFoundationDv;

    private WindowsMfPlayer EnsureMfPlayer()
    {
        if (_mfPlayer is not null) return _mfPlayer;
        _mfPlayer = new WindowsMfPlayer(DispatcherQueue, MfVideoElement);
        _mfPlayer.PositionUpdated += OnMfPositionUpdated;
        _mfPlayer.PlaybackStateChanged += OnMfPlaybackStateChanged;
        _mfPlayer.MediaOpened += OnMfMediaOpened;
        _mfPlayer.MediaEnded += OnMfMediaEnded;
        _mfPlayer.MediaFailed += OnMfMediaFailed;
        return _mfPlayer;
    }

    private void SetActiveEngineSurface(bool useMf)
    {
        _usingWindowsMf = useMf;
        if (!useMf) PlayerErrorBar.IsOpen = false;
        _suppressMfDanmaku = useMf;
        DanmakuLayer.ApplySettings(AppServices.Settings.Current, _suppressMfDanmaku);
        UpdateDanmakuToggleLabel();
        _mfPlayer?.Dispose();
        _mfPlayer = null;
        _mfFailure = null;
        AudioBtn.IsEnabled = !useMf;
        if (useMf)
        {
            _stallTimer?.Stop();
            VideoSurface.EnableMpv(false);
            VideoSurface.Visibility = Visibility.Collapsed;
            _hdrStatus = null;
            _hudProps.Clear();
            MfVideoElement.Visibility = Visibility.Visible;
            AppLog.Info("MF", "mpv detached, independent MF player");
        }
        else
        {
            MfVideoElement.Visibility = Visibility.Collapsed;
            VideoSurface.Visibility = Visibility.Visible;
            VideoSurface.IsHitTestVisible = true;
            VideoSurface.EnableMpv(true);
        }
    }

    private async Task LoadNativeMfAsync(DashVideoStream? video, string? localPath = null)
    {
        if (_windowClosingCleanupDone) return;
        WindowsMfPlayer? mf = null;
        try
        {
            SetActiveEngineSurface(true);
            VideoSurface.IsHitTestVisible = false;
            DisplayInfo.SetKeepScreenOn(false);
            _currentPosSec = 0;
            _updatingSeekFromEngine = true;
            SeekSlider.Value = 0;
            _updatingSeekFromEngine = false;
            UpdateTimeText();
            _loggedFirstFrame = false;
            _activeDvConfig = null;
            _dvProbeUrl = null;
            _pendingPauseAfterLoad = false;
            _isPaused = true;
            _eofReached = false;
            _seekHoldUntilTick = 0;
            PlayerErrorBar.IsOpen = false;
            BufferingRing.IsActive = true;
            BufferingRing.Visibility = Visibility.Visible;
            DanmakuLayer.UpdatePlaybackState(0, false);
            _heartbeatTimer?.Start();
            ShowOsc();
            var aac = _playResult?.AudioStreams
                .Where(a => a.Kind == AudioTrackKind.Normal && (a.Codecs?.Equals("mp4a.40.2", StringComparison.OrdinalIgnoreCase) ?? true))
                .OrderByDescending(a => a.Bandwidth).FirstOrDefault();
            AudioBtn.Content = localPath != null ? "内置音轨" : aac == null ? "仅视频" : "AAC";
            mf = EnsureMfPlayer();
            mf.TraceSession($"cid={_currentCid} mpvActive={VideoSurface.Engine != null} danmakuSuppressed={_suppressMfDanmaku}");
            AppLog.Info("MF", $"trace={mf.LogFile} cid={_currentCid} mpvActive={VideoSurface.Engine != null}");
            bool ok = await mf.LoadAsync(video, aac, VolumeSlider.Value, _isMuted, AppServices.Settings.Current.PlaybackSpeed, false, localPath);
            if (!ReferenceEquals(mf, _mfPlayer) || _windowClosingCleanupDone) return;
            if (!ok) { OnMfMediaFailed(mf.Failure); return; }
            _activeDvConfig = mf.Dv;
            if (mf.ActiveAudioLabel == "无 AAC · 仅视频") AudioBtn.Content = "仅视频";
            if (mf.InspectOnly)
            {
                BufferingRing.IsActive = false;
                BufferingRing.Visibility = Visibility.Collapsed;
                PlayerErrorBar.Severity = InfoBarSeverity.Success;
                PlayerErrorBar.Message = $"仅检查码流 · {mf.Dv?.ProfileLabel} · 发现 RPU · {mf.TypeLabel}。未启动解码。关闭设置里的“仅检查码流”后重新打开视频即可播放。";
                PlayerErrorBar.IsOpen = true;
                ShowOsc();
            }
            RefreshHudText();
        }
        catch (Exception ex)
        {
            if (!_windowClosingCleanupDone && ReferenceEquals(mf, _mfPlayer))
                OnMfMediaFailed($"0x{ex.HResult:X8} {ex.Message}");
        }
    }

    private void OnMfMediaOpened(double durationSec, uint width, uint height)
    {
        if (!_usingWindowsMf) return;
        BufferingRing.IsActive = false;
        BufferingRing.Visibility = Visibility.Collapsed;
        DisplayInfo.SetKeepScreenOn(true);

        if (durationSec > 0)
        {
            _durationSec = durationSec;
            _updatingSeekFromEngine = true;
            SeekSlider.Maximum = durationSec;
            _updatingSeekFromEngine = false;
            UpdateTimeText();
        }

        if (_pendingPauseAfterLoad)
        {
            _pendingPauseAfterLoad = false;
            _mfPlayer?.Pause();
        }

        if (_activeSubtitle is not null)
        {
            _ = LoadBilibiliSubtitleAsSrtAsync(_activeSubtitle);
        }
        else if (!_subtitlesManuallyCleared && AppServices.Settings.Current.SubtitlesEnabledByDefault && _extraInfo is { Subtitles.Count: > 0 })
        {
            _activeSubtitle = _extraInfo.Subtitles[0];
            _ = LoadBilibiliSubtitleAsSrtAsync(_activeSubtitle);
        }

        RefreshHudText();
    }

    private void OnMfPlaybackStateChanged(bool isPaused, bool isBuffering)
    {
        if (!_usingWindowsMf) return;
        _isPaused = isPaused;
        PlayPauseIcon.Glyph = isPaused ? "\uE768" : "\uE769";
        DanmakuLayer.UpdatePlaybackState(_currentPosSec, !isPaused && !_eofReached);
        DisplayInfo.SetKeepScreenOn(!isPaused);
        bool showBuf = isBuffering && !isPaused && !_eofReached;
        BufferingRing.IsActive = showBuf;
        BufferingRing.Visibility = showBuf ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnMfPositionUpdated(double pos, double dur, double buffered)
    {
        if (!_usingWindowsMf) return;

        if (dur > 0 && Math.Abs(dur - _durationSec) > 0.5)
        {
            _durationSec = dur;
            _updatingSeekFromEngine = true;
            SeekSlider.Maximum = dur;
            _updatingSeekFromEngine = false;
        }
        if (!_loggedFirstFrame && pos > 0.05)
        {
            _loggedFirstFrame = true;
            AppLog.Info("PlayerPage", $"Windows MF playback progressing: pos={pos:F2}s");
        }
        if (!_isSeeking && Environment.TickCount64 >= _seekHoldUntilTick)
        {
            _currentPosSec = pos;
            _updatingSeekFromEngine = true;
            SeekSlider.Value = Math.Clamp(pos, 0, Math.Max(SeekSlider.Maximum, pos));
            _updatingSeekFromEngine = false;
            UpdateTimeText();
            DanmakuLayer.UpdatePlaybackState(pos, !_isPaused && !_eofReached);
        }
        int seg = (int)(pos / 360.0) + 1;
        _ = EnsureDanmakuSegmentAsync(seg);
    }

    private void OnMfMediaEnded()
    {
        if (!_usingWindowsMf) return;
        _eofReached = true;
        _coreIdle = false;
        PlayPauseIcon.Glyph = "\uE768";
        BufferingRing.IsActive = false;
        BufferingRing.Visibility = Visibility.Collapsed;
        DanmakuLayer.UpdatePlaybackState(_currentPosSec, false);
        DisplayInfo.SetKeepScreenOn(false);
    }

    private void OnMfMediaFailed(string reason)
    {
        if (!_usingWindowsMf) return;
        _mfFailure = reason;
        _mfPlayer?.TraceSession($"session fail: {reason}");
        AppLog.Warn("MF", $"stopped without retry: {reason}");
        _mfPlayer?.Dispose();
        _mfPlayer = null;
        _isPaused = true;
        BufferingRing.IsActive = false;
        BufferingRing.Visibility = Visibility.Collapsed;
        DanmakuLayer.UpdatePlaybackState(_currentPosSec, false);
        DisplayInfo.SetKeepScreenOn(false);
        PlayerErrorBar.Severity = InfoBarSeverity.Error;
        PlayerErrorBar.Message = "MF 已停止，未自动重试。" + reason + (_navArgs?.LocalMfFile == null ? " 可手动切回桌面杜比。" : "");
        PlayerErrorBar.IsOpen = true;
        ShowOsc();
    }

    private void UpdateStreamBadges(DashVideoStream video, DashAudioStream? audio)
    {
        QualityBtn.Content = StreamSelector.GetQualityLabel(video.Qn);
        CodecBtn.Content = FormatShortCodecLabel(video.Codecid, video.Codecs);
        AudioBtn.Content = FormatShortAudioLabel(audio);

        if (video.IsDolbyVision)
        {
            StreamHdrBadge.Visibility = Visibility.Visible;
            StreamHdrBadge.Background = (Brush)Application.Current.Resources["DvBadgeBrush"];
            StreamHdrBadgeText.Text = "杜比视界";
            App.MainWin?.SetTitleFormatBadge("DV");
        }
        else if (video.IsHdr)
        {
            StreamHdrBadge.Visibility = Visibility.Visible;
            StreamHdrBadge.Background = (Brush)Application.Current.Resources["HdrBadgeBrush"];
            StreamHdrBadgeText.Text = "HDR10";
            App.MainWin?.SetTitleFormatBadge("HDR10");
        }
        else
        {
            StreamHdrBadge.Visibility = Visibility.Collapsed;
            App.MainWin?.SetTitleFormatBadge("SDR");
        }
    }

    private void BindDetailPanel(VideoDetailInfo detail)
    {
        PlayerTitleText.Text = detail.Title;
        DetailTitleText.Text = detail.Title;
        _currentOwnerMid = detail.OwnerMid;
        _currentOwnerName = detail.OwnerName;
        _currentOwnerFace = detail.OwnerFace;
        OwnerNameText.Text = detail.OwnerName;
        OwnerProfileBtn.IsEnabled = detail.OwnerMid > 0;
        OwnerSubHintText.Text = detail.OwnerMid > 0 ? "进入 UP 主主页" : string.Empty;
        if (Uri.TryCreate(detail.OwnerFace, UriKind.Absolute, out var faceUri))
            OwnerAvatar.ProfilePicture = new BitmapImage(faceUri) { DecodePixelWidth = 96 };
        DetailStatsText.Text = $"{FormatUtils.FormatCount(detail.ViewCount)} 播放 · {FormatUtils.FormatCount(detail.DanmakuCount)} 弹幕 · {FormatUtils.FormatCount(detail.LikeCount)} 点赞";
        DetailDescText.Text = detail.Description;

        _pagesItems.Clear();
        foreach (var p in detail.Pages) _pagesItems.Add(p);
        if (_pagesItems.Count > 1)
        {
            PagesHeaderText.Text = $"分P列表 ({_pagesItems.Count})";
            PagesPanel.Visibility = Visibility.Visible;
        }
        else
        {
            PagesPanel.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadRelatedAsync(string bvid, CancellationToken ct)
    {
        try
        {
            var rel = await AppServices.Api.GetRelatedVideosAsync(bvid, ct);
            if (ct.IsCancellationRequested) return;
            _relatedItems.Clear();
            foreach (var v in rel.Take(15))
                _relatedItems.Add(new VideoCardDisplay(v));
        }
        catch { }
    }

    private async Task EnsureDanmakuSegmentAsync(int segIndex, CancellationToken ct = default)
    {
        if (_currentCid <= 0 || segIndex < 1 || !_loadedDmSegments.Add(segIndex)) return;
        try
        {
            var items = await AppServices.Api.GetDanmakuSegmentAsync(_currentCid, segIndex, ct);
            if (!ct.IsCancellationRequested)
                DanmakuLayer.AddSegmentItems(items);
        }
        catch { }
    }

    private void OnMpvFileLoaded(MpvEngine engine)
    {
        BufferingRing.IsActive = false;
        BufferingRing.Visibility = Visibility.Collapsed;
        DisplayInfo.SetKeepScreenOn(true);

        if (_pendingPauseAfterLoad && ReferenceEquals(engine, VideoSurface.Engine))
        {
            _pendingPauseAfterLoad = false;
            engine.SetProperty("pause", true);
        }

        if (_activeSubtitle is not null)
        {
            _ = LoadBilibiliSubtitleAsSrtAsync(_activeSubtitle, engine);
        }
        else if (!_subtitlesManuallyCleared && AppServices.Settings.Current.SubtitlesEnabledByDefault && _extraInfo is { Subtitles.Count: > 0 })
        {
            _activeSubtitle = _extraInfo.Subtitles[0];
            _ = LoadBilibiliSubtitleAsSrtAsync(_activeSubtitle, engine);
        }

        if (ReferenceEquals(engine, VideoSurface.Engine))
            VideoSurface.ClearHdrMetadataIfNeeded();
    }

    private async Task LoadBilibiliSubtitleAsSrtAsync(SubtitleTrackInfo sub, MpvEngine? targetEngine = null)
    {
        _subtitlesManuallyCleared = false;
        _activeSubtitle = sub;
        try
        {
            byte[] jsonBytes = await AppServices.Client.GetBytesAsync(sub.Url, includeCookies: false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (!doc.RootElement.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Array)
                return;

            var sb = new StringBuilder();
            var vtt = new StringBuilder();
            vtt.AppendLine("WEBVTT");
            vtt.AppendLine();
            int idx = 1;
            foreach (var item in body.EnumerateArray())
            {
                if (!item.TryGetProperty("from", out var fromEl) || !item.TryGetProperty("to", out var toEl)) continue;
                double from = fromEl.GetDouble();
                double to = toEl.GetDouble();
                string content = item.TryGetProperty("content", out var cEl) ? (cEl.GetString() ?? string.Empty) : string.Empty;
                if (string.IsNullOrWhiteSpace(content)) continue;
                sb.AppendLine(idx.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine($"{FormatSrtTime(from)} --> {FormatSrtTime(to)}");
                sb.AppendLine(content);
                sb.AppendLine();

                vtt.AppendLine($"{FormatVttTime(from)} --> {FormatVttTime(to)}");
                vtt.AppendLine(content);
                vtt.AppendLine();
                idx++;
            }

            if (idx == 1) return;
            string dir = Path.Combine(Path.GetTempPath(), "BiliVision.HDRAnalyzer", "subs");
            Directory.CreateDirectory(dir);
            string srtPath = Path.Combine(dir, $"{_currentCid}_{sub.Language}.srt");
            string vttPath = Path.Combine(dir, $"{_currentCid}_{sub.Language}.vtt");
            await File.WriteAllTextAsync(srtPath, sb.ToString(), Encoding.UTF8);
            await File.WriteAllTextAsync(vttPath, vtt.ToString(), Encoding.UTF8);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (targetEngine is not null)
                    targetEngine.AddSubtitle(srtPath, sub.LanguageDoc);
                else if (_usingWindowsMf)
                    _mfPlayer?.SetSubtitleFile(vttPath);
                else
                    VideoSurface.WithEngine(eng => eng.AddSubtitle(srtPath, sub.LanguageDoc));
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("PlayerPage", $"Subtitle load failed: {ex.Message}");
        }
    }

    private static string FormatSrtTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2},{ts.Milliseconds:D3}";
    }

    private static string FormatVttTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds:D3}";
    }

    private void OnMpvEndFile(MpvEndFileEvent ev)
    {
        if (_usingWindowsMf) return;
        DisplayInfo.SetKeepScreenOn(false);
        if (ev.IsEof)
        {
            _eofReached = true;
            _coreIdle = false;
            _stallTimer?.Stop();
            PlayPauseIcon.Glyph = "\uE768";
            UpdateBufferingIndicator();
            return;
        }
        if (ev.IsError)
        {
            if (_activeVideo is not null)
            {
                var urls = _activeVideo.AllUrls().ToList();
                if (_videoUrlTryIndex + 1 < urls.Count)
                {
                    _videoUrlTryIndex++;
                    AppLog.Warn("PlayerPage", $"Primary CDN failed (code={ev.ErrorCode}), switching to backupUrl #{_videoUrlTryIndex}");
                    ApplyStreamSelection(new StreamSelection(_activeVideo, _activeAudio), _currentPosSec);
                    return;
                }
            }
            PlayerErrorBar.Severity = InfoBarSeverity.Error;
            PlayerErrorBar.Message = $"播放出错 (mpv code={ev.ErrorCode})";
            PlayerErrorBar.IsOpen = true;
            BufferingRing.IsActive = false;
            BufferingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void OnMpvPropertyChanged(string name, object? val)
    {
        if (_usingWindowsMf) return;
        if (name == "video-params/gamma" && val is string gamma && _navArgs?.IsLive != true)
        {
            if (_activeVideo?.IsDolbyVision == true)
                App.MainWin?.SetTitleFormatBadge("DV");
            else if (gamma.Equals("pq", StringComparison.OrdinalIgnoreCase))
                App.MainWin?.SetTitleFormatBadge("HDR10");
            else if (gamma.Equals("hlg", StringComparison.OrdinalIgnoreCase))
                App.MainWin?.SetTitleFormatBadge("HLG");
            else if (_activeVideo?.IsHdr != true)
                App.MainWin?.SetTitleFormatBadge("SDR");
        }

        switch (name)
        {
            case "time-pos" when val is double pos:
                if (!_loggedFirstFrame && pos > 0.05)
                {
                    _loggedFirstFrame = true;
                    AppLog.Info("PlayerPage", $"Playback progressing: time-pos={pos:F2}s");
                }
                if (!_isSeeking && Environment.TickCount64 >= _seekHoldUntilTick)
                {
                    _currentPosSec = pos;
                    _updatingSeekFromEngine = true;
                    SeekSlider.Value = pos;
                    _updatingSeekFromEngine = false;
                    UpdateTimeText();
                    DanmakuLayer.UpdatePlaybackState(pos, !_isPaused && !_eofReached);
                }
                int seg = (int)(pos / 360.0) + 1;
                _ = EnsureDanmakuSegmentAsync(seg);
                break;

            case "duration" when val is double dur && dur > 0:
                _durationSec = dur;
                _updatingSeekFromEngine = true;
                SeekSlider.Maximum = dur;
                _updatingSeekFromEngine = false;
                UpdateTimeText();
                break;

            case "pause" when val is bool paused:
                _isPaused = paused;
                PlayPauseIcon.Glyph = paused ? "\uE768" : "\uE769";
                DanmakuLayer.UpdatePlaybackState(_currentPosSec, !paused && !_eofReached);
                DisplayInfo.SetKeepScreenOn(!paused);
                UpdateBufferingIndicator();
                break;

            case "eof-reached" when val is bool eof:
                _eofReached = eof;
                if (eof)
                {
                    _stallTimer?.Stop();
                    PlayPauseIcon.Glyph = "\uE768";
                    DanmakuLayer.UpdatePlaybackState(_currentPosSec, false);
                    DisplayInfo.SetKeepScreenOn(false);
                }
                UpdateBufferingIndicator();
                break;

            case "core-idle" when val is bool idle:
                _coreIdle = idle;
                UpdateBufferingIndicator();
                break;

            default:
                _hudProps[name] = val?.ToString() ?? "--";
                break;
        }
    }

    private void UpdateBufferingIndicator()
    {
        bool showBuf = _coreIdle && !_isPaused && !_eofReached;
        BufferingRing.IsActive = showBuf;
        BufferingRing.Visibility = showBuf ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TogglePlayOrReplay()
    {
        if (_usingWindowsMf)
        {
            if (_eofReached || (_durationSec > 1 && _currentPosSec >= _durationSec - 0.5))
            {
                _eofReached = false;
                _mfPlayer?.SeekAbsolute(0);
                _mfPlayer?.Play();
            }
            else
            {
                _mfPlayer?.TogglePause();
            }
            return;
        }

        VideoSurface.WithEngine(eng =>
        {
            if (_eofReached || (_durationSec > 1 && _currentPosSec >= _durationSec - 0.5))
            {
                eng.SeekAbsolute(0);
                eng.SetProperty("pause", false);
            }
            else
            {
                eng.TogglePause();
            }
        });
    }

    private void UpdateTimeText()
    {
        TimeText.Text = $"{FormatUtils.FormatDurationMs(_currentPosSec)} / {FormatUtils.FormatDurationMs(_durationSec)}";
    }

    private void BuildQualityMenu(PlayUrlResult result)
    {
        QualityFlyout.Items.Clear();
        var qns = result.VideoStreams.Select(v => v.Qn).Distinct().OrderByDescending(q => q).ToList();
        foreach (int qn in qns)
        {
            var mi = new ToggleMenuFlyoutItem
            {
                Text = StreamSelector.GetQualityLabel(qn),
                IsChecked = _activeVideo?.Qn == qn
            };
            mi.Click += (_, _) =>
            {
                if (_playResult is null) return;
                _videoUrlTryIndex = 0;
                var sel = StreamSelector.SelectStreams(_playResult, AppServices.Settings.Current, overrideQn: qn, overrideAudioId: _activeAudio?.Id);
                ApplyStreamSelection(sel, _currentPosSec);
                BuildQualityMenu(_playResult);
                BuildCodecMenu(_playResult);
            };
            QualityFlyout.Items.Add(mi);
        }
    }

    private void BuildCodecMenu(PlayUrlResult result)
    {
        CodecFlyout.Items.Clear();
        if (_activeVideo is null) return;
        var streams = result.VideoStreams.Where(v => v.Qn == _activeVideo.Qn).ToList();
        foreach (var st in streams)
        {
            var mi = new ToggleMenuFlyoutItem
            {
                Text = $"{StreamSelector.GetCodecLabel(st.Codecid, st.Codecs)} ({st.Bandwidth / 1000} kbps)",
                IsChecked = st.Codecid == _activeVideo.Codecid && st.BaseUrl == _activeVideo.BaseUrl
            };
            mi.Click += (_, _) =>
            {
                _videoUrlTryIndex = 0;
                ApplyStreamSelection(new StreamSelection(st, _activeAudio), _currentPosSec);
                BuildCodecMenu(result);
            };
            CodecFlyout.Items.Add(mi);
        }
    }

    private void BuildAudioMenu(PlayUrlResult result)
    {
        AudioFlyout.Items.Clear();
        foreach (var aud in result.AudioStreams)
        {
            var mi = new ToggleMenuFlyoutItem
            {
                Text = aud.DisplayLabel,
                IsChecked = _activeAudio?.Id == aud.Id
            };
            mi.Click += (_, _) =>
            {
                if (_activeVideo is null) return;
                _videoUrlTryIndex = 0;
                _audioUrlTryIndex = 0;
                ApplyStreamSelection(new StreamSelection(_activeVideo, aud), _currentPosSec);
                BuildAudioMenu(result);
            };
            AudioFlyout.Items.Add(mi);
        }
    }

    private static string FormatShortCodecLabel(int codecid, string? codecs)
    {
        if (codecid == 13) return "AV1";
        if (codecid == 12) return "HEVC";
        if (codecid == 7) return "AVC";
        string c = codecs ?? string.Empty;
        if (c.StartsWith("av01", StringComparison.OrdinalIgnoreCase)) return "AV1";
        if (c.StartsWith("hev", StringComparison.OrdinalIgnoreCase) ||
            c.StartsWith("hvc", StringComparison.OrdinalIgnoreCase) ||
            c.StartsWith("dvh", StringComparison.OrdinalIgnoreCase)) return "HEVC";
        return "AVC";
    }

    private static string FormatShortAudioLabel(DashAudioStream? audio)
    {
        if (audio is null) return "音轨";
        return audio.Id switch
        {
            30250 => "全景声",
            30251 => "Hi-Res",
            30280 => "192K",
            30232 => "132K",
            30216 => "64K",
            _ => audio.Kind switch
            {
                AudioTrackKind.DolbyAtmos => "全景声",
                AudioTrackKind.HiResFlac => "Hi-Res",
                _ => "音轨"
            }
        };
    }

    private static readonly (HdrOutputMode Mode, string Label)[] HdrModeDefinitions =
    [
        (HdrOutputMode.Auto, "自动检测 (HDR 屏默认满血 scRGB 16F)"),
        (HdrOutputMode.DolbyVisionTvLed, "桌面杜比 · 满血 scRGB 16F (推荐 · libplacebo)"),
        (HdrOutputMode.WindowsMediaFoundationDv, "原生 MF 杜比 · 亮度分析 (HEVC + AAC)"),
        (HdrOutputMode.KeepDesktopHdr, "桌面杜比 · 稳定兼容 (8-bit sRGB 合成)"),
        (HdrOutputMode.Passthrough, "HDR10 PQ 直通 (10-bit · 会切至 HDR10)"),
        (HdrOutputMode.SdrToneMap, "强制 SDR 色调映射")
    ];

    private void BuildHdrModeMenu()
    {
        HdrModeFlyout.Items.Clear();
        foreach (var (mode, label) in HdrModeDefinitions)
        {
            var mi = new ToggleMenuFlyoutItem
            {
                Text = label,
                IsChecked = AppServices.Settings.Current.HdrOutputMode == mode
            };
            mi.Click += (_, _) => SwitchHdrMode(mode);
            HdrModeFlyout.Items.Add(mi);
        }
    }

    private void SwitchHdrMode(HdrOutputMode mode)
    {
        if (_navArgs?.LocalMfFile != null) return;
        _mfFailure = null;
        AppServices.Settings.Current.HdrOutputMode = mode;
        AppServices.Settings.Save();
        UpdateHdrModeButtonText();
        BuildHdrModeMenu();
        PlayerErrorBar.IsOpen = false;
        UpdateDanmakuSafeArea();

        if (ShouldUseWindowsMf(_activeVideo))
        {
            ShowTransientToast("切换到原生 MF，实验模式从头播放");
            _ = LoadNativeMfAsync(_activeVideo);
            return;
        }

        nint hwnd = App.MainWin?.Hwnd ?? 0;
        if (_usingWindowsMf)
        {
            double resumeAt = _currentPosSec;
            _pendingPauseAfterLoad = false;
            SetActiveEngineSurface(false);
            if (_activeVideo != null)
            {
                UpdateStreamBadges(_activeVideo, _activeAudio);
                if (_activeVideo.IsDolbyVision) _ = ProbeDolbyVisionConfigAsync(_activeVideo);
            }
            ReloadActiveMediaOnEmbeddedEngine(resumeAt);
            ShowTransientToast($"已切换至 {HdrModeBtn.Content} (libmpv)");
            return;
        }

        if (mode == HdrOutputMode.WindowsMediaFoundationDv && _activeVideo is not { IsDolbyVision: true })
        {
            ShowTransientToast("ℹ️ 当前非杜比视界片源，保持 libmpv 满血 scRGB 16F 播放");
        }

        if (HdrController.RequiresEngineRecreate(_hdrStatus, mode, hwnd))
        {
            double resumeAt = _currentPosSec;
            _pendingPauseAfterLoad = _isPaused;
            AppLog.Info("PlayerPage", $"Recreating embedded MpvEngine for HDR mode switch -> {mode} at {resumeAt:F2}s");
            VideoSurface.RecreateEngine();
            ReloadActiveMediaOnEmbeddedEngine(resumeAt);
        }
        else
        {
            VideoSurface.WithEngine(eng =>
            {
                if (hwnd != 0) _hdrStatus = HdrController.ApplyRuntime(eng, hwnd, AppServices.Settings.Current);
            });
        }
    }

    private void ReloadActiveMediaOnEmbeddedEngine(double resumeAt)
    {
        if (_navArgs?.IsLive == true && !string.IsNullOrWhiteSpace(_livePlayUrl))
        {
            VideoSurface.WithEngine(eng => eng.LoadSingleStream(_livePlayUrl));
        }
        else if (_activeVideo is not null)
        {
            var urls = _activeVideo.AllUrls().ToList();
            string videoUrl = urls.Count > 0 ? urls[_videoUrlTryIndex % urls.Count] : _activeVideo.BaseUrl;
            string? audioUrl = CurrentAudioUrl();
            VideoSurface.WithEngine(eng =>
            {
                eng.LoadDashStream(videoUrl, audioUrl, resumeAt);
                ArmStallWatchdog(resumeAt);
            });
        }
        else if (_playResult is { ProgressiveUrls.Count: > 0 })
        {
            VideoSurface.WithEngine(eng => eng.LoadSingleStream(_playResult.ProgressiveUrls[0], resumeAt));
        }
    }

    private void BuildSubtitleMenu(IReadOnlyList<SubtitleTrackInfo> subs)
    {
        SubtitleFlyout.Items.Clear();
        var offItem = new MenuFlyoutItem { Text = "关闭字幕" };
        offItem.Click += (_, _) =>
        {
            _subtitlesManuallyCleared = true;
            _activeSubtitle = null;
            _mfPlayer?.SetSubtitleFile(null);
            VideoSurface.WithEngine(eng => eng.ClearSubtitles());
        };
        SubtitleFlyout.Items.Add(offItem);

        foreach (var sub in subs)
        {
            var mi = new MenuFlyoutItem { Text = sub.LanguageDoc };
            mi.Click += (_, _) => _ = LoadBilibiliSubtitleAsSrtAsync(sub);
            SubtitleFlyout.Items.Add(mi);
        }
    }

    private void BuildSpeedMenu()
    {
        SpeedFlyout.Items.Clear();
        foreach (double spd in new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0 })
        {
            var mi = new MenuFlyoutItem { Text = $"{spd:0.##}x" };
            mi.Click += (_, _) => ApplyPlaybackSpeed(spd);
            SpeedFlyout.Items.Add(mi);
        }
    }

    private void ApplyPlaybackSpeed(double spd)
    {
        SpeedBtn.Content = $"{spd:0.##}x";
        AppServices.Settings.Current.PlaybackSpeed = spd;
        DanmakuLayer.SetPlaybackSpeed(spd);
        _mfPlayer?.SetSpeed(spd);
        bool isNormalSpeed = Math.Abs(spd - 1.0) < 0.01;
        VideoSurface.WithEngine(eng =>
        {
            eng.SetProperty("speed", spd);
            if (AppServices.Settings.Current.AudioSpdifPassthrough)
            {
                // Compressed S/PDIF/HDMI bitstreams (E-AC-3/Atmos/TrueHD) cannot be time-stretched;
                // temporarily decode to PCM when speed != 1.0 to prevent crackling and slow stutter.
                eng.TrySetProperty("audio-spdif", isNormalSpeed ? HdrController.SpdifCodecs : "");
                eng.ReloadAudio();
            }
        });
    }

    private void UpdateHdrModeButtonText()
    {
        HdrModeBtn.Content = AppServices.Settings.Current.HdrOutputMode switch
        {
            HdrOutputMode.KeepDesktopHdr => "兼容杜比",
            HdrOutputMode.DolbyVisionTvLed => "满血scRGB",
            HdrOutputMode.WindowsMediaFoundationDv => "原生 MF",
            HdrOutputMode.Passthrough => "HDR10",
            HdrOutputMode.SdrToneMap => "SDR",
            _ => "自动"
        };
    }

    private void UpdateVisionMpvVisibility()
    {
        string path = AppServices.Settings.Current.VisionMpvPath?.Trim() ?? string.Empty;
        VisionMpvBtn.Visibility = !string.IsNullOrWhiteSpace(path) && File.Exists(path)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // -------------------------------------------------------------------------
    // VisionMPV External TV-LED Launch
    // -------------------------------------------------------------------------

    private void LaunchVisionMpv_Click(object sender, RoutedEventArgs e)
    {
        if (_activeVideo is null)
        {
            PlayerErrorBar.Message = "当前暂无可跳转的视频流";
            PlayerErrorBar.IsOpen = true;
            return;
        }
        LaunchInVisionMpv(_activeVideo.BaseUrl, _activeAudio?.BaseUrl, PlayerTitleText.Text);
    }

    private void LaunchInVisionMpv(string videoUrl, string? audioUrl, string title)
    {
        string path = AppServices.Settings.Current.VisionMpvPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            path = TryAutoDetectVisionMpv() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            PlayerErrorBar.Severity = InfoBarSeverity.Informational;
            PlayerErrorBar.Message = "未找到 VisionMPV 可执行文件，请在「设置」中指定 VisionMPV.exe 路径以联动硬件 TV-LED。";
            PlayerErrorBar.IsOpen = true;
            return;
        }

        try
        {
            var psi = new ProcessStartInfo(path) { UseShellExecute = false };
            psi.ArgumentList.Add($"--referrer=https://www.bilibili.com/");
            psi.ArgumentList.Add($"--user-agent={BiliClient.DefaultUserAgent}");
            psi.ArgumentList.Add($"--force-media-title={title}");
            if (!string.IsNullOrWhiteSpace(audioUrl))
                psi.ArgumentList.Add($"--audio-file={audioUrl}");
            psi.ArgumentList.Add(videoUrl);

            Process.Start(psi);
            if (_usingWindowsMf) _mfPlayer?.Pause();
            VideoSurface.WithEngine(eng => eng.SetProperty("pause", true));
            AppLog.Info("PlayerPage", $"Launched VisionMPV at {path}");
        }
        catch (Exception ex)
        {
            AppLog.Error("PlayerPage", "LaunchInVisionMpv failed", ex);
            PlayerErrorBar.Severity = InfoBarSeverity.Error;
            PlayerErrorBar.Message = $"启动 VisionMPV 失败：{ex.Message}";
            PlayerErrorBar.IsOpen = true;
        }
    }

    internal static string? TryAutoDetectVisionMpv()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VisionMPV", "VisionMPV.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VisionMPV", "VisionMPV.exe"),
            @"C:\VisionMPV\VisionMPV.exe",
            @"D:\VisionMPV\VisionMPV.exe"
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    // -------------------------------------------------------------------------
    // Live Danmaku & Subtitle Style Flyout Handlers
    // -------------------------------------------------------------------------

    private void StyleFlyout_Opening(object? sender, object e)
    {
        _flyoutOpen = true;
        _cursorHideTimer?.Stop();
        SetCursorHidden(false);
        SyncStyleFlyoutUi();
    }

    private void StyleFlyout_Closed(object? sender, object e)
    {
        _flyoutOpen = false;
        ShowOsc();
        ScheduleFullscreenCursorAutoHide();
    }

    private void SyncStyleFlyoutUi()
    {
        _syncingStyleUi = true;
        var s = AppServices.Settings.Current;
        SelectComboTag(OscDmStrokeCombo, s.DanmakuStroke.ToString());
        SelectComboTag(OscDmFontCombo, s.DanmakuFontFamily);
        OscDmBoldSwitch.IsOn = s.DanmakuBold;
        OscDmFontSizeSlider.Value = s.DanmakuFontSize;
        OscDmFontSizeValueText.Text = $"{s.DanmakuFontSize}px";
        OscDmOpacitySlider.Value = s.DanmakuOpacity;
        SelectComboTag(OscDmAreaCombo, s.DanmakuArea.ToString("0.##", CultureInfo.InvariantCulture));
        OscDmSpeedSlider.Value = s.DanmakuSpeed;

        OscSubDefaultSwitch.IsOn = s.SubtitlesEnabledByDefault;
        SelectComboTag(OscSubFontCombo, s.SubtitleFontFamily);
        SelectComboTag(OscSubColorCombo, s.SubtitleColor);
        OscSubBoldSwitch.IsOn = s.SubtitleBold;
        OscSubSizeSlider.Value = s.SubtitleFontSize;
        OscSubSizeValueText.Text = $"{s.SubtitleFontSize}";
        OscSubBorderSlider.Value = s.SubtitleBorderSize;
        OscSubBgSlider.Value = s.SubtitleBgOpacity;
        OscSubPosSlider.Value = s.SubtitlePosition;
        _syncingStyleUi = false;
    }

    private static void SelectComboTag(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void SaveAndApplyDanmaku()
    {
        var s = AppServices.Settings.Current;
        AppServices.Settings.Save();
        DanmakuLayer.ApplySettings(s, _suppressMfDanmaku);
    }

    private void SaveAndApplySubtitles()
    {
        var s = AppServices.Settings.Current;
        AppServices.Settings.Save();
        VideoSurface.WithEngine(eng => HdrController.ApplySubtitleStyleRuntime(eng, s));
    }

    private void OscDmStrokeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingStyleUi || OscDmStrokeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (Enum.TryParse<DanmakuStrokeStyle>(tag, out var st)) { AppServices.Settings.Current.DanmakuStroke = st; SaveAndApplyDanmaku(); }
    }

    private void OscDmFontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingStyleUi || OscDmFontCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        AppServices.Settings.Current.DanmakuFontFamily = tag;
        SaveAndApplyDanmaku();
    }

    private void OscDmBoldSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.DanmakuBold = OscDmBoldSwitch.IsOn;
        SaveAndApplyDanmaku();
    }

    private void OscDmFontSizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        int size = AppSettings.NormalizeDanmakuFontSize((int)Math.Round(e.NewValue));
        OscDmFontSizeValueText.Text = $"{size}px";
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.DanmakuFontSize = size;
        SaveAndApplyDanmaku();
    }

    private void OscDmOpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.DanmakuOpacity = e.NewValue;
        SaveAndApplyDanmaku();
    }

    private void OscDmAreaCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingStyleUi || OscDmAreaCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (double.TryParse(tag, CultureInfo.InvariantCulture, out double area)) { AppServices.Settings.Current.DanmakuArea = area; SaveAndApplyDanmaku(); }
    }

    private void OscDmSpeedSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.DanmakuSpeed = e.NewValue;
        SaveAndApplyDanmaku();
    }

    private void OscSubDefaultSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingStyleUi) return;
        bool on = OscSubDefaultSwitch.IsOn;
        AppServices.Settings.Current.SubtitlesEnabledByDefault = on;
        AppServices.Settings.Save();
        if (!on)
        {
            _subtitlesManuallyCleared = true;
            _activeSubtitle = null;
            _mfPlayer?.SetSubtitleFile(null);
            VideoSurface.WithEngine(eng => eng.ClearSubtitles());
        }
        else if (_extraInfo is { Subtitles.Count: > 0 })
        {
            _ = LoadBilibiliSubtitleAsSrtAsync(_extraInfo.Subtitles[0]);
        }
    }

    private void OscSubFontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingStyleUi || OscSubFontCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        AppServices.Settings.Current.SubtitleFontFamily = tag;
        SaveAndApplySubtitles();
    }

    private void OscSubColorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingStyleUi || OscSubColorCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        AppServices.Settings.Current.SubtitleColor = tag;
        SaveAndApplySubtitles();
    }

    private void OscSubBoldSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.SubtitleBold = OscSubBoldSwitch.IsOn;
        SaveAndApplySubtitles();
    }

    private void OscSubSizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        int size = AppSettings.NormalizeSubtitleFontSize((int)Math.Round(e.NewValue));
        OscSubSizeValueText.Text = $"{size}";
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.SubtitleFontSize = size;
        SaveAndApplySubtitles();
    }

    private void OscSubBorderSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.SubtitleBorderSize = e.NewValue;
        SaveAndApplySubtitles();
    }

    private void OscSubBgSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.SubtitleBgOpacity = e.NewValue;
        SaveAndApplySubtitles();
    }

    private void OscSubPosSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.SubtitlePosition = (int)e.NewValue;
        SaveAndApplySubtitles();
    }

    // -------------------------------------------------------------------------
    // VisionMPV-style Diagnostic HUD
    // -------------------------------------------------------------------------

    private static readonly object ComparisonLock = new();

    // F8 deliberately leaves the HUD and controls hidden if they are hidden already.
    private void MarkComparison()
    {
        try
        {
            string context = $"fullscreen={App.MainWin?.IsFullscreen} hud={_hudVisible} controls={_oscVisible} " +
                $"danmaku={AppServices.Settings.Current.DanmakuEnabled && !_suppressMfDanmaku} cid={_currentCid} qn={_activeVideo?.Qn} codec={_activeVideo?.Codecs}";
            if (_usingWindowsMf)
            {
                _mfPlayer?.Mark(context);
                return;
            }
            if (VideoSurface.Engine is not { } engine) return;
            string[] keys = ["time-pos", "video-params/w", "video-params/h", "video-params/primaries",
                "video-params/gamma", "video-params/sig-peak", "video-params/max-pq-y", "video-params/avg-pq-y", "video-params/colormatrix", "video-params/colorlevels",
                "video-out-params/gamma", "video-out-params/primaries", "target-trc", "target-peak",
                "target-prim", "tone-mapping", "hdr-compute-peak", "hwdec-current"];
            string Read(string k)
            {
                try { return engine.GetPropertyString(k) ?? "?"; }
                catch { return "?"; }
            }
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} MARK mpv {context} mode={_hdrStatus?.EffectiveMode} " +
                $"configuredPeak={_hdrStatus?.TargetPeakNits} configuredWhite={_hdrStatus?.SdrWhiteNits} " +
                string.Join(" ", keys.Select(k => $"{k}={Read(k)}"));
            var hwnd = App.MainWin?.Hwnd ?? 0;
            _ = Task.Run(() =>
            {
                try
                {
                    string display;
                    try { display = MfSignalMonitor.Describe(DisplayInfo.Query(hwnd)); } catch { display = "?"; }
                    Directory.CreateDirectory(MfTraceLog.Folder);
                    var file = Path.Combine(MfTraceLog.Folder, $"mpv-comparison-{DateTime.Now:yyyyMMdd}-{Environment.ProcessId}.log");
                    lock (ComparisonLock) File.AppendAllText(file, $"{line} {display}{Environment.NewLine}");
                }
                catch (Exception e) { AppLog.Warn("comparison", e.Message); }
            });
        }
        catch (Exception ex) { AppLog.Warn("comparison", ex.Message); }
    }

    private void ToggleHud()
    {
        _hudVisible = !_hudVisible;
        _mfPlayer?.TraceSession($"HUD visible={_hudVisible}");
        DiagHud.Visibility = _hudVisible ? Visibility.Visible : Visibility.Collapsed;
        if (_hudVisible)
        {
            RefreshHudText();
            _hudTimer?.Start();
        }
        else
        {
            _hudTimer?.Stop();
        }
    }

    private async Task ProbeDolbyVisionConfigAsync(DashVideoStream video)
    {
        var urls = video.AllUrls().ToList();
        if (urls.Count == 0) return;
        string probeKey = $"{video.Qn}:{video.Codecs}:{video.InitializationRange}:{urls[0]}";
        if (string.Equals(_dvProbeUrl, probeKey, StringComparison.Ordinal)) return;
        _dvProbeUrl = probeKey;
        _activeDvConfig = null;

        long endByte = 4095;
        if (SidxParser.TryParseByteRange(video.InitializationRange, out long initStart, out long initEnd) &&
            initStart == 0 && initEnd >= 64 && initEnd <= 64 * 1024)
        {
            endByte = initEnd;
        }

        foreach (string url in urls)
        {
            try
            {
                byte[] initBytes = await AppServices.Client.GetRangeBytesAsync(url, 0, endByte, _loadCts?.Token ?? CancellationToken.None);
                var parsed = DolbyVisionMetadataParser.ParseFromInitBytes(initBytes);
                if (parsed is not null && string.Equals(_dvProbeUrl, probeKey, StringComparison.Ordinal))
                {
                    _activeDvConfig = parsed;
                    AppLog.Info("PlayerPage", $"Parsed {parsed.BoxType} v{parsed.VersionMajor}.{parsed.VersionMinor} {parsed.ProfileLabel} L{parsed.Level} ({parsed.LayersSummary})");
                    DispatcherQueue.TryEnqueue(RefreshHudText);
                }
                return;
            }
            catch (OperationCanceledException) { return; }
            catch { }
        }
    }

    private void RefreshHudText()
    {
        if (!_hudVisible) return;
        AnalysisLine.Text = _analysisText;
        string Get(string k) => _hudProps.TryGetValue(k, out var v) ? v : "--";
        var eng = VideoSurface.Engine;
        string Live(string k) => eng?.GetPropertyString(k) ?? Get(k);
        static bool TryParseDouble(string? s, out double val)
            => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val) && !double.IsNaN(val) && !double.IsInfinity(val);

        string streamType = _activeVideo?.IsDolbyVision == true
            ? "杜比视界 (Dolby Vision)"
            : _activeVideo?.IsHdr == true
                ? "HDR10 / PQ"
                : "SDR";

        string dispHw = _hdrStatus?.Display is { } d
            ? $"{d.BestLabel} [{d.DeviceName}] ({(d.IsHdr ? "WinHDR 开" : "WinHDR 关")}, {d.BitsPerColor}-bit)"
            : "--";

        if (_usingWindowsMf)
        {
            HudEngineBadge.Text = _mfPlayer?.Local == true ? "Windows MF · 本地对照" : "Windows MF · 自定义样本源";
            var mf = _mfPlayer;
            if (mf?.InspectOnly == true) HudEngineBadge.Text = "Windows MF · 仅检查码流";
            HudDetailsText.Text =
                $"片源：{mf?.ActiveVideoCodecs ?? "本地 / 待识别"}  {mf?.VideoWidth}×{mf?.VideoHeight}  {mf?.ActiveAudioLabel}\n" +
                BuildDolbyVisionHudLines(true, null) +
                $"输入属性：{mf?.TypeLabel}\n已送入样本：{mf?.SampleLabel}\n" +
                $"DolbyVisionPlugin.dll：{(mf?.PluginSeen == true ? "进程已加载" : "未观察到")}\n" +
                $"{mf?.SignalLabel}\n" +
                $"杜比目标亮度、映射曲线、RPU 处理和 HDMI 模式未验证\n" +
                $"日志：{mf?.LogFile ?? _mfFailure}";
            return;
        }

        HudEngineBadge.Text = "libmpv gpu-next · D3D11 (libplacebo)";
        string dispState = _hdrStatus is not null
            ? _hdrStatus.EffectiveMode switch
            {
                HdrOutputMode.KeepDesktopHdr => "桌面杜比 · 稳定兼容 (8-bit sRGB 合成)",
                HdrOutputMode.DolbyVisionTvLed => $"桌面杜比 · 满血 scRGB 16F (target-trc=scrgb / 峰值 {_hdrStatus.TargetPeakNits:F0} nits / SDR白 {_hdrStatus.SdrWhiteNits:F0} nits)",
                HdrOutputMode.Passthrough => $"HDR10 PQ 直通 (峰值 {_hdrStatus.TargetPeakNits:F0} nits / SDR白 {_hdrStatus.SdrWhiteNits:F0} nits)",
                _ => $"SDR 色调映射 ({AppServices.Settings.Current.ToneMappingCurve})"
            }
            : "未知";

        string fpsStr = TryParseDouble(Get("estimated-vf-fps"), out double fpsVal) ? $"{fpsVal:F2}" : Get("estimated-vf-fps");
        string cacheStr = TryParseDouble(Get("demuxer-cache-duration"), out double cacheVal) ? $"{cacheVal:F1}" : Get("demuxer-cache-duration");
        string sigPeakRaw = Live("video-params/sig-peak");
        string sigPeakStr = TryParseDouble(sigPeakRaw, out double spVal)
            ? $"{spVal:F2}x (~{spVal * 203.0:F0} nits)"
            : sigPeakRaw;

        string colormatrix = Get("video-params/colormatrix");
        string dvSection = (_activeVideo?.IsDolbyVision == true ||
                            _activeDvConfig is not null ||
                            colormatrix.Equals("dolbyvision", StringComparison.OrdinalIgnoreCase))
            ? BuildDolbyVisionHudLines(isWindowsMf: false, eng: eng)
            : BuildHdrMetadataLineIfPresent(eng);

        HudDetailsText.Text =
            $"片源色彩：{streamType} | 编码：{_activeVideo?.Codecs ?? Get("video-codec")}\n" +
            dvSection +
            $"解码输出：{Get("video-params/w")}x{Get("video-params/h")} @ {fpsStr} fps | 硬解：{Get("hwdec-current")}\n" +
            $"像素格式：{Get("video-params/pixelformat")} (HW: {Get("video-params/hw-pixelformat")})\n" +
            $"色彩空间：{Get("video-params/primaries")} / {Get("video-params/gamma")} / {colormatrix} (峰值 {sigPeakStr})\n" +
            $"显示输出：{dispState}\n" +
            $"显示设备：{dispHw}\n" +
            $"音频输出：{Get("audio-codec-name")} | 缓冲：{cacheStr}s | 丢帧：{Get("frame-drop-count")}";
    }

    private string BuildDolbyVisionHudLines(bool isWindowsMf, MpvEngine? eng)
    {
        static bool TryD(string? s, out double v)
            => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v);

        var sb = new StringBuilder(256);

        // Line 1: Container dvcC/dvvC profile, level, RPU/BL/EL presence
        if (_activeDvConfig is { } cfg)
        {
            sb.AppendLine($"杜比配置：{cfg.ProfileLabel} · Level {cfg.Level} ({cfg.BoxType} v{cfg.VersionMajor}.{cfg.VersionMinor} · {cfg.LayersSummary})");
        }
        else if (eng is not null)
        {
            string? prof = eng.GetPropertyString("current-tracks/video/dolby-vision-profile");
            string? lvl = eng.GetPropertyString("current-tracks/video/dolby-vision-level");
            if (!string.IsNullOrWhiteSpace(prof))
                sb.AppendLine($"杜比配置：Profile {prof}{(string.IsNullOrWhiteSpace(lvl) ? "" : $" · Level {lvl}")}");
        }

        if (isWindowsMf || eng is null)
            return sb.ToString();

        // Line 2: Live per-frame RPU status & L1 dynamic brightness + mastering display luminance
        string? cm = eng.GetPropertyString("video-params/colormatrix");
        bool rpuActive = string.Equals(cm, "dolbyvision", StringComparison.OrdinalIgnoreCase);

        var rpuParts = new List<string>(4);
        rpuParts.Add(rpuActive ? "RPU 已激活 (libplacebo 逐帧重塑)" : "未检测到 RPU (回退基础层)");

        if (TryD(eng.GetPropertyString("video-params/max-pq-y"), out double maxPq) && maxPq > 0)
        {
            double maxNits = DolbyVisionMetadataParser.PqCodeToNits(maxPq);
            if (TryD(eng.GetPropertyString("video-params/avg-pq-y"), out double avgPq) && avgPq > 0)
            {
                double avgNits = DolbyVisionMetadataParser.PqCodeToNits(avgPq);
                rpuParts.Add($"L1 实时峰值 {maxNits:F0} / 均值 {avgNits:F0} nits");
            }
            else
            {
                rpuParts.Add($"L1 实时峰值 {maxNits:F0} nits");
            }
        }
        else if (TryD(eng.GetPropertyString("video-params/sig-peak"), out double sp) && sp > 0)
        {
            rpuParts.Add($"实时帧峰值 ~{sp * 203.0:F0} nits");
        }

        if (TryD(eng.GetPropertyString("video-params/max-luma"), out double maxLuma) && maxLuma > 0)
        {
            string minStr = TryD(eng.GetPropertyString("video-params/min-luma"), out double minLuma) && minLuma > 0
                ? $"{minLuma:0.####}~"
                : string.Empty;
            rpuParts.Add($"母版 {minStr}{maxLuma:F0} nits");
        }

        if (TryD(eng.GetPropertyString("video-params/max-cll"), out double maxCll) && maxCll > 0)
        {
            string fallStr = TryD(eng.GetPropertyString("video-params/max-fall"), out double maxFall) && maxFall > 0
                ? $" / MaxFALL {maxFall:F0}"
                : string.Empty;
            rpuParts.Add($"MaxCLL {maxCll:F0}{fallStr}");
        }

        sb.AppendLine($"杜比 RPU：{string.Join(" | ", rpuParts)}");
        return sb.ToString();
    }

    private static string BuildHdrMetadataLineIfPresent(MpvEngine? eng)
    {
        if (eng is null) return string.Empty;
        static bool TryD(string? s, out double v)
            => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v);

        var parts = new List<string>(3);
        if (TryD(eng.GetPropertyString("video-params/max-luma"), out double maxLuma) && maxLuma > 0)
        {
            string minStr = TryD(eng.GetPropertyString("video-params/min-luma"), out double minLuma) && minLuma > 0
                ? $"{minLuma:0.####}~"
                : string.Empty;
            parts.Add($"母版 {minStr}{maxLuma:F0} nits");
        }
        if (TryD(eng.GetPropertyString("video-params/max-cll"), out double maxCll) && maxCll > 0)
        {
            string fallStr = TryD(eng.GetPropertyString("video-params/max-fall"), out double maxFall) && maxFall > 0
                ? $" / MaxFALL {maxFall:F0}"
                : string.Empty;
            parts.Add($"MaxCLL {maxCll:F0}{fallStr}");
        }
        return parts.Count > 0 ? $"HDR 元数据：{string.Join(" | ", parts)}\n" : string.Empty;
    }

    // -------------------------------------------------------------------------
    // UI Interactions & Shortcuts
    // -------------------------------------------------------------------------

    private void ShowOsc()
    {
        if (_capturingFrame) return;
        bool wasHidden = !_oscVisible || OscLayer.Visibility != Visibility.Visible;
        _oscVisible = true;
        OscLayer.Visibility = Visibility.Visible;
        OscLayer.IsHitTestVisible = true;

        if (wasHidden)
        {
            var vis = ElementCompositionPreview.GetElementVisual(OscLayer);
            var comp = vis.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
            var anim = comp.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0f, vis.Opacity);
            anim.InsertKeyFrame(1f, 1f, ease);
            anim.Duration = TimeSpan.FromMilliseconds(160);
            vis.StartAnimation("Opacity", anim);
        }

        UpdateDanmakuSafeArea();
        App.MainWin?.SetPlayerOverlayHintVisible(true);
        _oscTimer?.Start();
    }

    private void HideOsc()
    {
        if (!_oscVisible) return;
        _oscVisible = false;
        _gamepadMenu = false;
        _oscTimer?.Stop();
        OscLayer.IsHitTestVisible = false;
        SeekPreviewBubble.Visibility = Visibility.Collapsed;
        App.MainWin?.SetPlayerOverlayHintVisible(false);

        var vis = ElementCompositionPreview.GetElementVisual(OscLayer);
        var comp = vis.Compositor;
        var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(1f, 1f));
        var anim = comp.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(1f, 0f, ease);
        anim.Duration = TimeSpan.FromMilliseconds(180);
        vis.StartAnimation("Opacity", anim);
        batch.Completed += (_, _) =>
        {
            batch.Dispose();
            if (!_oscVisible)
            {
                OscLayer.Visibility = Visibility.Collapsed;
                UpdateDanmakuSafeArea();
                if (_cursorHidden && App.MainWin is { IsFullscreen: true } win)
                    CursorInterop.ApplyCursorImmediate(hidden: true, win.Hwnd);
            }
        };
        batch.End();
    }

    private void OnWindowFullscreenChanged(bool isFullscreen)
    {
        _mfPlayer?.TraceSession($"fullscreen={isFullscreen}");
        FullscreenIcon.Glyph = isFullscreen ? "\uE73F" : "\uE740";
        UpdateResponsivePlayerLayout();
        PlayStageTransitionAnimation();
        if (isFullscreen)
        {
            ScheduleFullscreenCursorAutoHide();
        }
        else
        {
            _cursorHideTimer?.Stop();
            SetCursorHidden(false);
        }
        IsTabStop = true;
        Focus(FocusState.Programmatic);
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            _cursorHideTimer?.Stop();
            SetCursorHidden(false);
        }
        else if (App.MainWin?.IsFullscreen == true)
        {
            ScheduleFullscreenCursorAutoHide();
        }
    }

    private bool HasOpenNonTooltipPopup()
    {
        var xamlRoot = XamlRoot;
        if (xamlRoot is null) return false;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not null && popup.Child is not ToolTip)
                return true;
        }
        return false;
    }

    private void SetCursorHidden(bool hidden)
    {
        nint hwnd = App.MainWin?.Hwnd ?? 0;
        if (_cursorHidden == hidden)
        {
            if (hidden) CursorInterop.ApplyCursorImmediate(hidden: true, hwnd);
            return;
        }
        if (hidden)
        {
            var blank = CursorInterop.GetHiddenCursor();
            if (blank is null) return;
            ProtectedCursor = blank;
            VideoSurface.SetOverrideCursor(blank);
            _cursorHidden = true;
            CursorInterop.ApplyCursorImmediate(hidden: true, hwnd);
        }
        else
        {
            ProtectedCursor = null;
            VideoSurface.SetOverrideCursor(null);
            _cursorHidden = false;
            CursorInterop.ApplyCursorImmediate(hidden: false, hwnd);
        }
    }

    private void ScheduleFullscreenCursorAutoHide()
    {
        _cursorHideTimer?.Stop();
        if (App.MainWin?.IsFullscreen == true)
            _cursorHideTimer?.Start();
    }

    private void TryHideFullscreenCursor()
    {
        if (App.MainWin?.IsFullscreen != true)
        {
            SetCursorHidden(false);
            return;
        }

        if (_flyoutOpen || _isSeeking || _commentsDrawerOpen || HasOpenNonTooltipPopup())
        {
            _cursorHideTimer?.Start();
            return;
        }

        if (_oscVisible && !_gamepadMenu)
            HideOsc();

        SetCursorHidden(true);
    }

    private void Page_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pos = e.GetCurrentPoint(this).Position;
        if (!_hasLastCursorPos)
        {
            _lastCursorPos = pos;
            _hasLastCursorPos = true;
            if (App.MainWin?.IsFullscreen == true && !_cursorHidden)
                ScheduleFullscreenCursorAutoHide();
            return;
        }

        double dx = pos.X - _lastCursorPos.X;
        double dy = pos.Y - _lastCursorPos.Y;
        if (dx * dx + dy * dy < 2.25) // ignore layout-triggered synthetic PointerMoved at same spot
            return;

        _lastCursorPos = pos;
        SetCursorHidden(false);
        ScheduleFullscreenCursorAutoHide();
    }

    private void Page_PointerActivity(object sender, PointerRoutedEventArgs e)
    {
        SetCursorHidden(false);
        ScheduleFullscreenCursorAutoHide();
    }

    private void Page_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        // During fullscreen presenter transition or OSC collapse, WinUI can fire a synthetic
        // PointerExited while the physical pointer is still inside the fullscreen window;
        // do not cancel auto-hide in that case.
        nint hwnd = App.MainWin?.Hwnd ?? 0;
        if (App.MainWin?.IsFullscreen == true && CursorInterop.IsCursorInsideWindow(hwnd))
            return;

        _cursorHideTimer?.Stop();
        SetCursorHidden(false);
        _hasLastCursorPos = false;
        _hasLastStagePointerPos = false;
    }

    private void PlayStageTransitionAnimation()
    {
        if (StageGrid.ActualWidth < 10 || StageGrid.ActualHeight < 10) return;
        var vis = ElementCompositionPreview.GetElementVisual(StageGrid);
        var comp = vis.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));

        vis.CenterPoint = new Vector3((float)(StageGrid.ActualWidth * 0.5), (float)(StageGrid.ActualHeight * 0.5), 0f);

        var opAnim = comp.CreateScalarKeyFrameAnimation();
        opAnim.InsertKeyFrame(0f, 0.78f);
        opAnim.InsertKeyFrame(1f, 1.0f, ease);
        opAnim.Duration = TimeSpan.FromMilliseconds(220);
        vis.StartAnimation("Opacity", opAnim);

        var scaleAnim = comp.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0f, new Vector3(0.985f, 0.985f, 1f));
        scaleAnim.InsertKeyFrame(1f, Vector3.One, ease);
        scaleAnim.Duration = TimeSpan.FromMilliseconds(240);
        vis.StartAnimation("Scale", scaleAnim);
    }

    public void ShowTransientToast(string text)
    {
        ActionOsdText.Text = text;
        ActionOsdPill.Visibility = Visibility.Visible;
        var vis = ElementCompositionPreview.GetElementVisual(ActionOsdPill);
        var comp = vis.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
        var anim = comp.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(1f, 1f, ease);
        anim.Duration = TimeSpan.FromMilliseconds(120);
        vis.StartAnimation("Opacity", anim);
        _osdPillTimer?.Start();
    }

    private void HideActionOsdPill()
    {
        var vis = ElementCompositionPreview.GetElementVisual(ActionOsdPill);
        var comp = vis.Compositor;
        var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
        var anim = comp.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(1f, 0f);
        anim.Duration = TimeSpan.FromMilliseconds(180);
        vis.StartAnimation("Opacity", anim);
        batch.Completed += (_, _) =>
        {
            batch.Dispose();
            if (_osdPillTimer?.IsRunning != true)
                ActionOsdPill.Visibility = Visibility.Collapsed;
        };
        batch.End();
    }

    private void OscChrome_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateDanmakuSafeArea();

    private void InfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => UpdateDanmakuSafeArea();

    private void UpdateDanmakuSafeArea()
    {
        double top = 0;
        double bottom = 0;
        if (OscLayer.Visibility == Visibility.Visible)
        {
            top = Math.Max(top, TopOscBar.ActualHeight > 0 ? TopOscBar.ActualHeight + 4 : 56);
            bottom = Math.Max(bottom, BottomOscBar.ActualHeight > 0 ? BottomOscBar.ActualHeight + 4 : 96);
        }
        if (PlayerErrorBar.IsOpen)
        {
            double errH = PlayerErrorBar.ActualHeight > 0 ? PlayerErrorBar.ActualHeight : 48;
            top = Math.Max(top, 58 + errH + 6);
        }

        double stageH = StageGrid.ActualHeight;
        if (stageH > 120 && top + bottom > stageH - 80)
        {
            top = Math.Min(top, stageH * 0.4);
            bottom = Math.Min(bottom, stageH * 0.4);
        }

        var next = new Thickness(0, top, 0, bottom);
        if (!DanmakuLayer.Margin.Equals(next))
            DanmakuLayer.Margin = next;
    }

    private void StageGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pos = e.GetCurrentPoint(StageGrid).Position;
        if (_hasLastStagePointerPos)
        {
            double dx = pos.X - _lastStagePointerPos.X;
            double dy = pos.Y - _lastStagePointerPos.Y;
            if (dx * dx + dy * dy < 2.25)
                return;
        }
        _lastStagePointerPos = pos;
        _hasLastStagePointerPos = true;
        ShowOsc();
    }

    private void StageGrid_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, StageGrid) || ReferenceEquals(e.OriginalSource, VideoSurface))
            TogglePlayOrReplay();
        ShowOsc();
    }

    private void StageGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        App.MainWin?.ToggleFullscreen();
        UpdateFullscreenIcon();
    }

    private void StageGrid_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(StageGrid).Properties.MouseWheelDelta;
        if (delta == 0) return;
        AdjustVolume(delta > 0 ? 5 : -5);
        e.Handled = true;
    }

    private void AdjustVolume(double delta)
    {
        double next = Math.Clamp(Math.Round(VolumeSlider.Value + delta), 0, 100);
        if (_isMuted && next > 0)
        {
            _isMuted = false;
            MuteIcon.Glyph = "\uE767";
            _mfPlayer?.SetMuted(false);
            VideoSurface.WithEngine(eng => eng.SetProperty("mute", false));
        }
        VolumeSlider.Value = next;
        ShowTransientToast($"🔊 音量 {(int)next}%");
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlayOrReplay();

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        _isMuted = !_isMuted;
        MuteIcon.Glyph = _isMuted ? "\uE74F" : "\uE767";
        _mfPlayer?.SetMuted(_isMuted);
        VideoSurface.WithEngine(eng => eng.SetProperty("mute", _isMuted));
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingStyleUi) return;
        AppServices.Settings.Current.Volume = e.NewValue;
        AppServices.Settings.Save();
        _mfPlayer?.SetVolume(e.NewValue);
        VideoSurface.WithEngine(eng => eng.SetProperty("volume", e.NewValue));
    }

    private void SeekSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isSeeking = true;
        _oscTimer?.Stop();
        if (_durationSec > 0)
            UpdateSeekPreviewFromPointer(e);
    }

    private void SeekSlider_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_durationSec <= 0) return;
        if (_isSeeking)
            UpdateSeekPreviewAtSeconds(SeekSlider.Value);
        else
            UpdateSeekPreviewFromPointer(e);
    }

    private void SeekSlider_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSeeking)
            SeekPreviewBubble.Visibility = Visibility.Collapsed;
    }

    private void SeekSlider_PointerReleased(object sender, PointerRoutedEventArgs e) => FinishSeekDrag();

    private void SeekSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => FinishSeekDrag();

    private void FinishSeekDrag()
    {
        if (!_isSeeking) return;
        _isSeeking = false;
        SeekPreviewBubble.Visibility = Visibility.Collapsed;
        CommitSeek(SeekSlider.Value);
        ShowOsc();
        ScheduleFullscreenCursorAutoHide();
    }

    private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingSeekFromEngine) return;
        if (_isSeeking)
        {
            _currentPosSec = e.NewValue;
            UpdateTimeText();
            UpdateSeekPreviewAtSeconds(e.NewValue);
        }
        else if (_durationSec > 0 && Math.Abs(e.NewValue - _currentPosSec) > 0.6)
        {
            CommitSeek(e.NewValue);
        }
    }

    private void CommitSeek(double targetSec)
    {
        double clamped = Math.Clamp(targetSec, 0, _durationSec > 0 ? _durationSec : Math.Max(0, targetSec));
        _currentPosSec = clamped;
        _seekHoldUntilTick = Environment.TickCount64 + 450;
        _updatingSeekFromEngine = true;
        SeekSlider.Value = clamped;
        _updatingSeekFromEngine = false;
        UpdateTimeText();
        DanmakuLayer.UpdatePlaybackState(clamped, !_isPaused && !_eofReached);
        if (_usingWindowsMf)
        {
            _mfPlayer?.SeekAbsolute(clamped);
            return;
        }
        VideoSurface.WithEngine(eng =>
        {
            eng.SeekAbsolute(clamped);
            ArmStallWatchdog(clamped);
        });
    }

    private void OnMpvExternalFileOpenFailed(MpvEngine engine, string failedUrl)
    {
        if (_usingWindowsMf || _activeAudio is null) return;
        var audioUrls = _activeAudio.AllUrls().ToList();
        if (audioUrls.Count == 0) return;

        // Only fail over when the failed external URL belongs to the active audio stream
        string? curAudio = CurrentAudioUrl();
        bool matchesAudio =
            string.Equals(failedUrl, curAudio, StringComparison.Ordinal) ||
            audioUrls.Any(u => string.Equals(u, failedUrl, StringComparison.Ordinal)) ||
            failedUrl.Contains($"-{_activeAudio.Id}.m4s", StringComparison.OrdinalIgnoreCase);

        if (!matchesAudio) return;

        if (_audioUrlTryIndex + 1 < audioUrls.Count)
        {
            _audioUrlTryIndex++;
            string nextAudio = audioUrls[_audioUrlTryIndex];
            AppLog.Warn("PlayerPage", $"Audio CDN failed ({HostOf(failedUrl)}), switching to backup audio #{_audioUrlTryIndex} ({HostOf(nextAudio)})");
            engine.AddAudioTrack(nextAudio);
            ShowTransientToast("🔊 音轨线路异常，已自动切换备用线路");
        }
        else
        {
            AppLog.Error("PlayerPage", $"All {audioUrls.Count} audio CDN URLs failed for audioId={_activeAudio.Id}");
            PlayerErrorBar.Severity = InfoBarSeverity.Warning;
            PlayerErrorBar.Message = "音轨线路连接失败，请在底栏切换其他音轨或重试";
            PlayerErrorBar.IsOpen = true;
            UpdateDanmakuSafeArea();
        }
    }

    private string? CurrentAudioUrl()
    {
        if (_activeAudio is null) return null;
        var list = _activeAudio.AllUrls().ToList();
        return list.Count == 0 ? null : list[_audioUrlTryIndex % list.Count];
    }

    private static string HostOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";

    private void ArmStallWatchdog(double resumeSec)
    {
        if (_activeVideo is null || _navArgs?.IsLive == true) return;
        _gotPlaybackRestart = false;
        _stallResumeSec = Math.Max(0, resumeSec);
        _stallTimer?.Stop();
        _stallTimer?.Start();
    }

    private void OnPlaybackStallTimeout()
    {
        var eng = VideoSurface.Engine;
        if (_gotPlaybackRestart || _activeVideo is null || eng is null || _eofReached) return;

        string pfc = eng.GetPropertyString("paused-for-cache") ?? "?";
        string cache = eng.GetPropertyString("demuxer-cache-duration") ?? "?";
        string idle = eng.GetPropertyString("core-idle") ?? "?";
        string vw = eng.GetPropertyString("video-params/w") ?? "?";
        AppLog.Warn("PlayerPage",
            $"Playback stalled (no first frame in 7s) line={_videoUrlTryIndex} resume={_stallResumeSec:F1}s " +
            $"paused-for-cache={pfc} cache={cache} core-idle={idle} w={vw} retries={_stallRetries}");

        int lines = Math.Max(1, _activeVideo.AllUrls().Count());
        if (_stallRetries < Math.Max(3, lines))
        {
            _stallRetries++;
            _videoUrlTryIndex = (_videoUrlTryIndex + 1) % lines;
            ShowTransientToast("📶 加载缓慢，正在切换线路重试…");
            BufferingRing.IsActive = true;
            BufferingRing.Visibility = Visibility.Visible;
            // On retry with a history offset, open from 0 first and seek after PlaybackRestart
            // to bypass CDN/DASH initial-Range seek stalls that leave a black frame.
            double? startAt = _stallResumeSec > 0 ? _stallResumeSec : null;
            if (_stallResumeSec > 1.0 && _stallRetries >= 1)
            {
                _deferredSeekAfterRestartSec = _stallResumeSec;
                startAt = null;
            }
            ApplyStreamSelection(new StreamSelection(_activeVideo, _activeAudio), startAt);
        }
        else
        {
            PlayerErrorBar.Severity = InfoBarSeverity.Error;
            PlayerErrorBar.Message = "视频加载超时（已尝试切换全部线路），请检查网络后重试";
            PlayerErrorBar.IsOpen = true;
            BufferingRing.IsActive = false;
            BufferingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void SeekByDelta(double deltaSec)
    {
        double target = Math.Clamp(_currentPosSec + deltaSec, 0, _durationSec > 0 ? _durationSec : Math.Max(0, _currentPosSec + deltaSec));
        CommitSeek(target);
        string arrow = deltaSec >= 0 ? "⏩" : "⏪";
        string sign = deltaSec >= 0 ? "+" : "";
        ShowTransientToast($"{arrow} {sign}{deltaSec:0}s · {FormatUtils.FormatDurationMs(target)} / {FormatUtils.FormatDurationMs(_durationSec)}");
    }

    private void UpdateSeekPreviewFromPointer(PointerRoutedEventArgs e)
    {
        double w = SeekSlider.ActualWidth;
        if (w <= 4 || _durationSec <= 0) return;
        double x = Math.Clamp(e.GetCurrentPoint(SeekSlider).Position.X, 0, w);
        double sec = (x / w) * _durationSec;
        PositionSeekPreviewBubble(sec, x, w);
    }

    private void UpdateSeekPreviewAtSeconds(double sec)
    {
        double w = SeekSlider.ActualWidth;
        if (w <= 4 || _durationSec <= 0) return;
        double ratio = Math.Clamp(sec / _durationSec, 0, 1);
        PositionSeekPreviewBubble(sec, ratio * w, w);
    }

    private void PositionSeekPreviewBubble(double sec, double centerX, double sliderWidth)
    {
        SeekPreviewText.Text = FormatUtils.FormatDurationMs(sec);
        SeekPreviewBubble.Visibility = Visibility.Visible;
        SeekPreviewBubble.Measure(new Windows.Foundation.Size(200, 60));
        double bw = Math.Max(46, SeekPreviewBubble.DesiredSize.Width);
        SeekPreviewTransform.X = Math.Clamp(centerX - bw * 0.5, 0, Math.Max(0, sliderWidth - bw));
    }

    private void DanmakuToggle_Click(object sender, RoutedEventArgs e) => ToggleDanmaku();

    private void ToggleDanmaku()
    {
        var s = AppServices.Settings.Current;
        if (_suppressMfDanmaku)
        {
            _suppressMfDanmaku = false;
            s.DanmakuEnabled = true;
        }
        else s.DanmakuEnabled = !s.DanmakuEnabled;
        AppServices.Settings.Save();
        DanmakuLayer.ApplySettings(s, _suppressMfDanmaku);
        UpdateDanmakuToggleLabel();
    }

    private void UpdateDanmakuToggleLabel()
    {
        DanmakuToggleLabel.Text = !_suppressMfDanmaku && AppServices.Settings.Current.DanmakuEnabled ? "弹幕开" : "弹幕关";
    }

    private void ToggleHud_Click(object sender, RoutedEventArgs e) => ToggleHud();

    private void ToggleTheater_Click(object sender, RoutedEventArgs e)
    {
        _theaterMode = !_theaterMode;
        UpdateResponsivePlayerLayout();
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e)
    {
        App.MainWin?.ToggleFullscreen();
        UpdateFullscreenIcon();
    }

    private void UpdateFullscreenIcon()
    {
        bool fs = App.MainWin?.IsFullscreen == true;
        FullscreenIcon.Glyph = fs ? "\uE73F" : "\uE740";
        UpdateResponsivePlayerLayout();
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateResponsivePlayerLayout();

    private void StageGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsivePlayerLayout();
        UpdateDanmakuSafeArea();
    }

    private void UpdateResponsivePlayerLayout()
    {
        bool fs = App.MainWin?.IsFullscreen == true;
        TopOscBackBtn.Visibility = fs ? Visibility.Visible : Visibility.Collapsed;
        bool autoCollapseSide = ActualWidth > 0 && ActualWidth < 940;
        bool normallyHidden = fs || _theaterMode || autoCollapseSide;
        bool hideSide = !_commentsDrawerOpen && normallyHidden;

        double desiredSideW = _commentsDrawerOpen && fs ? UiScale.SidePanelWidthDrawer : UiScale.SidePanelWidthNormal;
        if (ActualWidth > 0)
            desiredSideW = Math.Min(desiredSideW, Math.Max(340, Math.Round(ActualWidth * 0.45)));
        SidePanelCol.Width = hideSide ? new GridLength(0) : new GridLength(desiredSideW);
        SidePanel.Visibility = hideSide ? Visibility.Collapsed : Visibility.Visible;
        CloseSidePanelBtn.Visibility = _commentsDrawerOpen && normallyHidden ? Visibility.Visible : Visibility.Collapsed;

        double stageW = StageGrid.ActualWidth;
        if (stageW <= 1) stageW = hideSide ? ActualWidth : Math.Max(320, ActualWidth - desiredSideW);
        if (stageW <= 1) return;

        bool showVolSlider = stageW >= 660;
        bool showTopLabels = stageW >= 620;
        bool showSecondary = stageW >= 820;
        bool showMedium = stageW >= 560;

        VolumeSlider.Visibility = showVolSlider ? Visibility.Visible : Visibility.Collapsed;
        DiagBtnLabel.Visibility = showTopLabels ? Visibility.Visible : Visibility.Collapsed;
        CommentsOscBtnLabel.Visibility = showTopLabels ? Visibility.Visible : Visibility.Collapsed;

        DmStyleBtn.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;
        CodecBtn.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;
        AudioBtn.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;
        SubStyleBtn.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;

        HdrModeBtn.Visibility = showMedium ? Visibility.Visible : Visibility.Collapsed;
        SubtitleBtn.Visibility = showMedium ? Visibility.Visible : Visibility.Collapsed;

        MoreOscBtn.Visibility = (!showSecondary || !showMedium) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MoreOscFlyout_Opening(object? sender, object e)
    {
        _flyoutOpen = true;
        _cursorHideTimer?.Stop();
        SetCursorHidden(false);
        MoreOscFlyout.Items.Clear();

        if (HdrModeBtn.Visibility == Visibility.Collapsed)
        {
            var hdrSub = new MenuFlyoutSubItem { Text = $"HDR 模式 ({HdrModeBtn.Content})" };
            foreach (var (mode, label) in HdrModeDefinitions)
            {
                var mi = new ToggleMenuFlyoutItem
                {
                    Text = label,
                    IsChecked = AppServices.Settings.Current.HdrOutputMode == mode
                };
                mi.Click += (_, _) => SwitchHdrMode(mode);
                hdrSub.Items.Add(mi);
            }
            MoreOscFlyout.Items.Add(hdrSub);
        }

        if (CodecBtn.Visibility == Visibility.Collapsed && _playResult is not null && _activeVideo is not null)
        {
            var codecSub = new MenuFlyoutSubItem { Text = $"视频编码 ({CodecBtn.Content})" };
            foreach (var st in _playResult.VideoStreams.Where(v => v.Qn == _activeVideo.Qn))
            {
                var mi = new ToggleMenuFlyoutItem
                {
                    Text = $"{StreamSelector.GetCodecLabel(st.Codecid, st.Codecs)} ({st.Bandwidth / 1000} kbps)",
                    IsChecked = st.Codecid == _activeVideo.Codecid && st.BaseUrl == _activeVideo.BaseUrl
                };
                mi.Click += (_, _) =>
                {
                    _videoUrlTryIndex = 0;
                    ApplyStreamSelection(new StreamSelection(st, _activeAudio), _currentPosSec);
                    BuildCodecMenu(_playResult);
                };
                codecSub.Items.Add(mi);
            }
            MoreOscFlyout.Items.Add(codecSub);
        }

        if (!_usingWindowsMf && AudioBtn.Visibility == Visibility.Collapsed && _playResult is { AudioStreams.Count: > 0 })
        {
            var audSub = new MenuFlyoutSubItem { Text = $"音轨 ({AudioBtn.Content})" };
            foreach (var aud in _playResult.AudioStreams)
            {
                var mi = new ToggleMenuFlyoutItem
                {
                    Text = aud.DisplayLabel,
                    IsChecked = _activeAudio?.Id == aud.Id
                };
                mi.Click += (_, _) =>
                {
                    if (_activeVideo is null) return;
                    _videoUrlTryIndex = 0;
                    _audioUrlTryIndex = 0;
                    ApplyStreamSelection(new StreamSelection(_activeVideo, aud), _currentPosSec);
                    BuildAudioMenu(_playResult);
                };
                audSub.Items.Add(mi);
            }
            MoreOscFlyout.Items.Add(audSub);
        }

        if (SubtitleBtn.Visibility == Visibility.Collapsed)
        {
            var subSub = new MenuFlyoutSubItem { Text = "字幕轨道" };
            var off = new MenuFlyoutItem { Text = "关闭字幕" };
            off.Click += (_, _) =>
            {
                _subtitlesManuallyCleared = true;
                _activeSubtitle = null;
                _mfPlayer?.SetSubtitleFile(null);
                VideoSurface.WithEngine(eng => eng.ClearSubtitles());
            };
            subSub.Items.Add(off);
            if (_extraInfo is { Subtitles.Count: > 0 })
            {
                foreach (var sub in _extraInfo.Subtitles)
                {
                    var mi = new MenuFlyoutItem { Text = sub.LanguageDoc };
                    mi.Click += (_, _) => _ = LoadBilibiliSubtitleAsSrtAsync(sub);
                    subSub.Items.Add(mi);
                }
            }
            MoreOscFlyout.Items.Add(subSub);
        }

        if (MoreOscFlyout.Items.Count > 0 && (DmStyleBtn.Visibility == Visibility.Collapsed || SubStyleBtn.Visibility == Visibility.Collapsed))
            MoreOscFlyout.Items.Add(new MenuFlyoutSeparator());

        if (DmStyleBtn.Visibility == Visibility.Collapsed)
        {
            var dmItem = new MenuFlyoutItem { Text = "弹幕样式调节..." };
            dmItem.Click += (_, _) => DanmakuStyleFlyout.ShowAt(MoreOscBtn);
            MoreOscFlyout.Items.Add(dmItem);
        }

        if (SubStyleBtn.Visibility == Visibility.Collapsed)
        {
            var subStyleItem = new MenuFlyoutItem { Text = "字幕样式设置..." };
            subStyleItem.Click += (_, _) => SubtitleStyleFlyout.ShowAt(MoreOscBtn);
            MoreOscFlyout.Items.Add(subStyleItem);
        }
    }

    private void BackBtn_Click(object sender, RoutedEventArgs e) => App.MainWin?.GoBack();

    private void PagesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PagesList.SelectedItem is VideoPageItem page && page.Cid != _currentCid)
        {
            _ = LoadCidStreamAsync(_currentBvid, page.Cid, _navArgs?.IsBangumi == true, _navArgs?.EpId, null, _loadCts?.Token ?? CancellationToken.None);
        }
    }

    private void RelatedList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is VideoCardDisplay card)
        {
            _ = LoadMediaAsync(new PlayerNavigationArgs
            {
                Bvid = card.Source.Bvid,
                Aid = card.Source.Aid,
                Cid = card.Source.Cid,
                Title = card.Source.Title
            });
        }
    }

    private async void LikeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentBvid)) return;
        try
        {
            bool ok = await AppServices.Api.LikeVideoAsync(_currentBvid, true);
            LikeBtnText.Text = ok ? "已点赞" : "请先登录";
        }
        catch (Exception ex)
        {
            LikeBtnText.Text = ex.Message;
        }
    }

    private async void OpenBrowser_Click(object sender, RoutedEventArgs e)
    {
        string url = _navArgs?.IsLive == true
            ? $"https://live.bilibili.com/{_navArgs.LiveRoomId}"
            : $"https://www.bilibili.com/video/{_currentBvid}";
        await Launcher.LaunchUriAsync(new Uri(url));
    }

    public bool TryCloseCommentsDrawer()
    {
        if (!_commentsDrawerOpen) return false;
        _commentsDrawerOpen = false;
        UpdateResponsivePlayerLayout();
        return true;
    }

    public bool HandleGlobalKeyDown(VirtualKey key, DependencyObject? focused)
    {
        switch (key)
        {
            case VirtualKey.Space:
                ShowOsc();
                TogglePlayOrReplay();
                ShowTransientToast(_isPaused ? "▶ 播放" : "⏸ 暂停");
                return true;
            case VirtualKey.F:
            case VirtualKey.F11:
                App.MainWin?.ToggleFullscreen();
                UpdateFullscreenIcon();
                return true;
            case VirtualKey.F6:
                _ = AnalyzeFrameAsync(true);
                return true;
            case VirtualKey.F7:
                _ = AnalyzeFrameAsync(false);
                return true;
            case VirtualKey.F8:
                MarkComparison();
                return true;
            case VirtualKey.I:
                ToggleHud();
                return true;
            case VirtualKey.D:
                ToggleDanmaku();
                ShowTransientToast(AppServices.Settings.Current.DanmakuEnabled ? "💬 弹幕已开启" : "💬 弹幕已关闭");
                return true;
            case VirtualKey.M:
                Mute_Click(this, new RoutedEventArgs());
                return true;
            case VirtualKey.Left:
                ShowOsc();
                SeekByDelta(-5);
                return true;
            case VirtualKey.Right:
                ShowOsc();
                SeekByDelta(5);
                return true;
            case VirtualKey.Up:
                if (IsInsideSidePanel(focused)) return false;
                AdjustVolume(5);
                return true;
            case VirtualKey.Down:
                if (IsInsideSidePanel(focused)) return false;
                AdjustVolume(-5);
                return true;
            default:
                return false;
        }
    }

    private bool IsInsideSidePanel(DependencyObject? node)
    {
        var cur = node;
        int guard = 0;
        while (cur is not null && guard++ < 128)
        {
            if (ReferenceEquals(cur, SidePanel)) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void Page_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Handled globally at MainWindow.WindowRootGrid_PreviewKeyDown so Space/Esc work
        // even when focus is on a button or lost after entering fullscreen.
    }

    // -------------------------------------------------------------------------
    // Xbox / XInput Gamepad Control Target
    // -------------------------------------------------------------------------

    private static readonly double[] SpeedSteps = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0];

    public void HandleGamepadAction(GamepadPlayerAction action)
    {
        if (action != GamepadPlayerAction.ToggleOsc)
            App.MainWin?.PulsePlayerGamepadHint();

        switch (action)
        {
            case GamepadPlayerAction.PlayPause:
                TogglePlayOrReplay();
                ShowTransientToast(_isPaused ? "▶ 播放" : "⏸ 暂停");
                break;
            case GamepadPlayerAction.BackOrExitFullscreen:
                if (_commentsDrawerOpen)
                {
                    _commentsDrawerOpen = false;
                    UpdateResponsivePlayerLayout();
                    return;
                }
                App.MainWin?.GoBack();
                break;
            case GamepadPlayerAction.SeekBackwardSmall:
                SeekByDelta(-10);
                break;
            case GamepadPlayerAction.SeekForwardSmall:
                SeekByDelta(10);
                break;
            case GamepadPlayerAction.SeekBackwardLarge:
                SeekByDelta(-30);
                break;
            case GamepadPlayerAction.SeekForwardLarge:
                SeekByDelta(30);
                break;
            case GamepadPlayerAction.VolumeUp:
                AdjustVolume(5);
                break;
            case GamepadPlayerAction.VolumeDown:
                AdjustVolume(-5);
                break;
            case GamepadPlayerAction.ToggleDanmaku:
                ToggleDanmaku();
                ShowTransientToast(AppServices.Settings.Current.DanmakuEnabled ? "💬 弹幕已开启" : "💬 弹幕已关闭");
                break;
            case GamepadPlayerAction.ToggleFullscreen:
                App.MainWin?.ToggleFullscreen();
                break;
            case GamepadPlayerAction.PrevOrSpeedDown:
                StepEpisodeOrSpeed(-1);
                break;
            case GamepadPlayerAction.NextOrSpeedUp:
                StepEpisodeOrSpeed(+1);
                break;
            case GamepadPlayerAction.ToggleHud:
                ToggleHud();
                break;
            case GamepadPlayerAction.ToggleOsc:
                SetGamepadMenuActive(!_gamepadMenu);
                break;
        }
    }

    public bool IsGamepadMenuActive => _gamepadMenu && _oscVisible;
    public bool IsGamepadPanelActive => _gamepadPanelMode && SidePanel.Visibility == Visibility.Visible;

    private void OnUiScaleChanged(int _) => UpdateResponsivePlayerLayout();

    private void OnDisplayProfileSwitched(DisplayProfileSwitchArgs args)
    {
        if (args.IsInitial) return;

        var s = AppServices.Settings.Current;
        DanmakuLayer.ApplySettings(s, _suppressMfDanmaku);
        VideoSurface.WithEngine(eng => HdrController.ApplySubtitleStyleRuntime(eng, s));
        SyncStyleFlyoutUi();
        UpdateHdrModeButtonText();
        BuildHdrModeMenu();
        UpdateResponsivePlayerLayout();

        bool hdrNeedsRestart = false;
        if (args.HdrModeChanged && VideoSurface.Engine is not null)
        {
            nint hwnd = App.MainWin?.Hwnd ?? 0;
            if (!HdrController.RequiresEngineRecreate(_hdrStatus, s.HdrOutputMode, hwnd))
            {
                _hdrStatus = HdrController.ApplyRuntime(VideoSurface.Engine, hwnd, s);
            }
            else
            {
                // Do not interrupt active playback with a forced SwapChain recreate; applies on next playback
                hdrNeedsRestart = true;
            }
        }

        string dispName = DisplayProfileService.Current.CurrentDisplayShortName;
        ShowTransientToast(hdrNeedsRestart
            ? $"🖥️ 已切换至 {dispName} 配置（HDR 模式将于下次播放生效）"
            : $"🖥️ 已切换至 {dispName} 配置");
    }

    private void OwnerProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentOwnerMid <= 0) return;
        if (App.MainWin?.IsFullscreen == true)
            App.MainWin.SetFullscreen(false);
        App.MainWin?.NavigateToUpSpace(new UpSpaceNavigationArgs(_currentOwnerMid, _currentOwnerName, _currentOwnerFace));
    }

    public void SetGamepadMenuActive(bool active)
    {
        if (active)
        {
            _gamepadPanelMode = false;
            _gamepadMenu = true;
            _gamepadOscSection = 0;
            ShowOsc();
            _oscTimer?.Stop();
            App.MainWin?.PulsePlayerGamepadHint();
            PlayPauseBtn.Focus(FocusState.Keyboard);
            ShowTransientToast("🎮 控件菜单：十字键选择 · LB/RB 切区 · A 确认 · B 退出");
        }
        else
        {
            _gamepadMenu = false;
            TryCloseFlyouts();
            HideOsc();
            // Park focus on the page itself so hidden OSC buttons cannot be triggered by Space/Enter
            IsTabStop = true;
            Focus(FocusState.Programmatic);
        }
    }

    public void ToggleGamepadCommentsPanel()
    {
        if (_gamepadPanelMode)
        {
            CloseGamepadCommentsPanel();
            return;
        }

        _gamepadMenu = false;
        TryCloseFlyouts();
        HideOsc();

        bool fs = App.MainWin?.IsFullscreen == true;
        bool normallyHidden = fs || _theaterMode || (ActualWidth > 0 && ActualWidth < 940);
        if (normallyHidden)
        {
            _commentsDrawerOpen = true;
            _cursorHideTimer?.Stop();
            SetCursorHidden(false);
            UpdateResponsivePlayerLayout();
        }

        _gamepadPanelMode = true;
        SetSideTab(showComments: true);
        FocusActiveSideTabContent(showComments: true);
        ShowTransientToast("💬 评论模式：十字键/右摇杆刷评 · LB/RB 切简介 · B 退出");
    }

    public void CloseGamepadCommentsPanel()
    {
        _gamepadPanelMode = false;
        if (_commentsDrawerOpen)
        {
            _commentsDrawerOpen = false;
            UpdateResponsivePlayerLayout();
            ScheduleFullscreenCursorAutoHide();
        }
        IsTabStop = true;
        Focus(FocusState.Programmatic);
    }

    public void SwitchGamepadPanelTab(int delta)
    {
        bool nextComments = !_commentsTabActive;
        SetSideTab(nextComments);
        FocusActiveSideTabContent(nextComments);
        ShowTransientToast(nextComments ? "💬 评论区" : "📄 简介 / UP主主页");
    }

    public void JumpGamepadOscSection(int delta)
    {
        bool sideVisible = SidePanel.Visibility == Visibility.Visible;
        int sectionCount = sideVisible ? 3 : 2;
        _gamepadOscSection = (_gamepadOscSection + delta + sectionCount) % sectionCount;

        if (!sideVisible && _gamepadOscSection == 1)
            _gamepadOscSection = 2;

        switch (_gamepadOscSection)
        {
            case 0:
                PlayPauseBtn.Focus(FocusState.Keyboard);
                ShowTransientToast("🎛 底部播控条");
                break;
            case 1:
                FocusActiveSideTabContent(_commentsTabActive);
                ShowTransientToast(_commentsTabActive ? "💬 右侧评论区" : "📄 右侧简介 / UP主");
                break;
            default:
                CommentsOscBtn.Focus(FocusState.Keyboard);
                ShowTransientToast("🔧 顶部功能栏 (评论 / 诊断 / 剧场)");
                break;
        }
    }

    public void ScrollActiveSidePanel(double deltaY)
    {
        ScrollViewer? sv = _commentsTabActive
            ? (_commentsScrollViewer ?? HomePage.FindScrollViewer(CommentsList))
            : InfoTabScroll;
        if (sv is null || sv.ScrollableHeight <= 1) return;
        double next = Math.Clamp(sv.VerticalOffset + deltaY, 0, sv.ScrollableHeight);
        sv.ChangeView(null, next, null, disableAnimation: true);
    }

    public DependencyObject? GetActiveGamepadScope() => SidePanel;

    private void FocusActiveSideTabContent(bool showComments)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (SidePanel.Visibility != Visibility.Visible) return;
            if (showComments)
            {
                if (_comments.Count > 0 && CommentsList.ContainerFromIndex(0) is Control firstComment)
                    firstComment.Focus(FocusState.Keyboard);
                else
                    SortHotBtn.Focus(FocusState.Keyboard);
            }
            else
            {
                if (OwnerProfileBtn.IsEnabled)
                    OwnerProfileBtn.Focus(FocusState.Keyboard);
                else
                    LikeBtn.Focus(FocusState.Keyboard);
            }
        });
    }

    public void KeepGamepadMenuAlive()
    {
        if (!_oscVisible)
        {
            bool keep = _gamepadMenu;
            ShowOsc();
            _gamepadMenu = keep;
        }
        _oscTimer?.Stop();
    }

    public bool TryCloseFlyouts()
    {
        bool any = false;
        FlyoutBase[] flyouts =
        [
            DanmakuStyleFlyout, SubtitleStyleFlyout, QualityFlyout, CodecFlyout, AudioFlyout,
            HdrModeFlyout, SubtitleFlyout, SpeedFlyout, MoreOscFlyout
        ];
        foreach (var f in flyouts)
        {
            if (f is not null && f.IsOpen)
            {
                f.Hide();
                any = true;
            }
        }
        return any;
    }

    private void StepEpisodeOrSpeed(int delta)
    {
        if (_pagesItems.Count > 1)
        {
            int curIdx = -1;
            for (int i = 0; i < _pagesItems.Count; i++)
            {
                if (_pagesItems[i].Cid == _currentCid) { curIdx = i; break; }
            }
            int nextIdx = curIdx + delta;
            if (nextIdx >= 0 && nextIdx < _pagesItems.Count)
            {
                PagesList.SelectedIndex = nextIdx;
                ShowTransientToast($"切换分P：P{nextIdx + 1} {_pagesItems[nextIdx].Title}");
                return;
            }
        }

        double curSpd = AppServices.Settings.Current.PlaybackSpeed;
        int bestIdx = 2;
        double minDiff = double.MaxValue;
        for (int i = 0; i < SpeedSteps.Length; i++)
        {
            double d = Math.Abs(SpeedSteps[i] - curSpd);
            if (d < minDiff) { minDiff = d; bestIdx = i; }
        }
        int nextSpdIdx = Math.Clamp(bestIdx + delta, 0, SpeedSteps.Length - 1);
        double spd = SpeedSteps[nextSpdIdx];
        ApplyPlaybackSpeed(spd);
        ShowTransientToast($"⚡ 倍速 {spd:0.##}x");
    }

    // -------------------------------------------------------------------------
    // Comments Panel (blbl-style dual-tab & fullscreen drawer)
    // -------------------------------------------------------------------------

    private void ResetCommentsState()
    {
        _comments.Clear();
        _commentsLoading = false;
        _commentsLoadedForAid = false;
        _commentNextCursor = 0;
        _commentNextOffset = null;
        _commentsIsEnd = false;
        _commentsTotalCount = 0;
        TabCommentsBtn.Content = "评论";
        CommentsStatusText.Text = string.Empty;
        LoadMoreCommentsBtn.Visibility = Visibility.Collapsed;
    }

    private void SetSideTab(bool showComments)
    {
        _commentsTabActive = showComments;
        InfoTabScroll.Visibility = showComments ? Visibility.Collapsed : Visibility.Visible;
        CommentsTabGrid.Visibility = showComments ? Visibility.Visible : Visibility.Collapsed;

        var subtle = Application.Current.Resources["SubtleButtonStyle"] as Style;
        var accent = Application.Current.Resources["AccentButtonStyle"] as Style;
        TabInfoBtn.Style = showComments ? subtle : accent;
        TabCommentsBtn.Style = showComments ? accent : subtle;

        if (showComments && !_commentsLoadedForAid && _currentAid > 0)
            _ = LoadCommentsPageAsync(reset: true);
    }

    private void TabInfoBtn_Click(object sender, RoutedEventArgs e) => SetSideTab(false);

    private void TabCommentsBtn_Click(object sender, RoutedEventArgs e) => SetSideTab(true);

    private void ToggleCommentsDrawer_Click(object sender, RoutedEventArgs e)
    {
        bool fs = App.MainWin?.IsFullscreen == true;
        bool normallyHidden = fs || _theaterMode || (ActualWidth > 0 && ActualWidth < 940);

        if (normallyHidden)
        {
            _commentsDrawerOpen = !_commentsDrawerOpen;
            if (_commentsDrawerOpen)
            {
                SetSideTab(true);
                _cursorHideTimer?.Stop();
                SetCursorHidden(false);
            }
            else
            {
                ScheduleFullscreenCursorAutoHide();
            }
            UpdateResponsivePlayerLayout();
        }
        else
        {
            SetSideTab(!_commentsTabActive);
        }

        if ((_commentsDrawerOpen || !normallyHidden) && _commentsTabActive)
            TabCommentsBtn.Focus(FocusState.Keyboard);
    }

    private void CloseSidePanelBtn_Click(object sender, RoutedEventArgs e)
    {
        _commentsDrawerOpen = false;
        UpdateResponsivePlayerLayout();
        ScheduleFullscreenCursorAutoHide();
    }

    private void SortHotBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_commentSortMode == 3) return;
        _commentSortMode = 3;
        UpdateCommentSortStyles();
        _ = LoadCommentsPageAsync(reset: true);
    }

    private void SortTimeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_commentSortMode == 2) return;
        _commentSortMode = 2;
        UpdateCommentSortStyles();
        _ = LoadCommentsPageAsync(reset: true);
    }

    private void UpdateCommentSortStyles()
    {
        var subtle = Application.Current.Resources["SubtleButtonStyle"] as Style;
        var accent = Application.Current.Resources["AccentButtonStyle"] as Style;
        SortHotBtn.Style = _commentSortMode == 3 ? accent : subtle;
        SortTimeBtn.Style = _commentSortMode == 2 ? accent : subtle;
    }

    private void RefreshComments_Click(object sender, RoutedEventArgs e) => _ = LoadCommentsPageAsync(reset: true);

    private void LoadMoreComments_Click(object sender, RoutedEventArgs e) => _ = LoadCommentsPageAsync(reset: false);

    private void CommentsList_Loaded(object sender, RoutedEventArgs e)
    {
        if (_commentsScrollViewer is not null) return;
        _commentsScrollViewer = FindDescendantScrollViewer(CommentsList);
        if (_commentsScrollViewer is not null)
            _commentsScrollViewer.ViewChanged += CommentsScrollViewer_ViewChanged;
    }

    private void CommentsScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_commentsLoading || _commentsIsEnd || _commentsScrollViewer is null) return;
        double remaining = _commentsScrollViewer.ScrollableHeight - _commentsScrollViewer.VerticalOffset;
        if (_commentsScrollViewer.ScrollableHeight > 80 && remaining < 240)
            _ = LoadCommentsPageAsync(reset: false);
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (cur is ScrollViewer sv) return sv;
            int count = VisualTreeHelper.GetChildrenCount(cur);
            for (int i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(cur, i));
        }
        return null;
    }

    private async Task LoadCommentsPageAsync(bool reset)
    {
        if (_commentsLoading) return;
        if (_navArgs?.IsLive == true || _currentAid <= 0)
        {
            CommentsStatusText.Text = _navArgs?.IsLive == true ? "直播间暂不支持评论区" : "暂无评论";
            LoadMoreCommentsBtn.Visibility = Visibility.Collapsed;
            return;
        }
        if (!reset && _commentsIsEnd) return;

        _commentsLoading = true;
        CommentsLoadingRing.IsActive = true;
        CommentsLoadingRing.Visibility = Visibility.Visible;
        LoadMoreCommentsBtn.Visibility = Visibility.Collapsed;

        long aidSnapshot = _currentAid;
        int sortSnapshot = _commentSortMode;
        if (reset)
        {
            _comments.Clear();
            _commentNextCursor = 0;
            _commentNextOffset = null;
            _commentsIsEnd = false;
            CommentsStatusText.Text = "正在加载评论...";
        }

        try
        {
            var page = await AppServices.Api.GetCommentsAsync(
                aidSnapshot,
                sortSnapshot,
                _commentNextCursor,
                _commentNextOffset,
                _loadCts?.Token ?? CancellationToken.None);

            if (aidSnapshot != _currentAid || sortSnapshot != _commentSortMode) return;

            var existing = new HashSet<long>(_comments.Select(c => c.Rpid));
            foreach (var item in page.Items)
            {
                if (existing.Add(item.Rpid))
                    _comments.Add(new CommentDisplayItem(item));
            }

            _commentsLoadedForAid = true;
            _commentNextCursor = page.NextCursor;
            _commentNextOffset = page.NextOffset;
            _commentsIsEnd = page.IsEnd;
            if (page.TotalCount > 0)
                _commentsTotalCount = page.TotalCount;

            TabCommentsBtn.Content = _commentsTotalCount > 0
                ? $"评论 ({FormatUtils.FormatCount(_commentsTotalCount)})"
                : "评论";

            if (_comments.Count == 0)
            {
                CommentsStatusText.Text = "暂无评论";
                LoadMoreCommentsBtn.Visibility = Visibility.Collapsed;
            }
            else if (_commentsIsEnd)
            {
                CommentsStatusText.Text = "— 没有更多评论了 —";
                LoadMoreCommentsBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                CommentsStatusText.Text = string.Empty;
                LoadMoreCommentsBtn.Visibility = Visibility.Visible;
            }

            if (reset && _gamepadPanelMode && _commentsTabActive && _comments.Count > 0)
            {
                FocusActiveSideTabContent(showComments: true);
            }

            AppLog.Info("PlayerPage", $"Loaded comments aid={aidSnapshot} sort={sortSnapshot} added={page.Items.Count} totalLoaded={_comments.Count} all={_commentsTotalCount} end={_commentsIsEnd}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Warn("PlayerPage", $"LoadCommentsPageAsync failed: {ex.Message}");
            CommentsStatusText.Text = $"评论加载失败：{ex.Message}";
            LoadMoreCommentsBtn.Visibility = Visibility.Visible;
        }
        finally
        {
            _commentsLoading = false;
            CommentsLoadingRing.IsActive = false;
            CommentsLoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void CommentsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CommentDisplayItem comment &&
            comment.ExpandButtonVisibility == Visibility.Visible)
        {
            _ = ExpandSubRepliesCoreAsync(comment);
        }
    }

    private void ExpandSubReplies_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not CommentDisplayItem comment)
            return;
        _ = ExpandSubRepliesCoreAsync(comment);
    }

    private async Task ExpandSubRepliesCoreAsync(CommentDisplayItem comment)
    {
        if (_currentAid <= 0 || comment.IsLoadingSubs || comment.ExpandButtonVisibility != Visibility.Visible)
            return;

        int nextPage = comment.IsExpanded ? comment.LoadedSubPage + 1 : 1;
        comment.SetLoadingSubs(true);
        try
        {
            var (items, _, hasMore) = await AppServices.Api.GetSubCommentsAsync(
                _currentAid,
                comment.Rpid,
                pn: nextPage,
                ps: 10,
                ct: _loadCts?.Token ?? CancellationToken.None);

            comment.ApplyLoadedSubReplies(items, nextPage, hasMore);
        }
        catch (Exception ex)
        {
            AppLog.Warn("PlayerPage", $"ExpandSubReplies failed: {ex.Message}");
            comment.SetLoadingSubs(false);
        }
    }
}
