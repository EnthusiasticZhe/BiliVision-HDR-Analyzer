using BiliVision.Core.Settings;
using BiliVision.Interop;
using BiliVision.Player;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliVision.Controls;

/// <summary>
/// Hosts libmpv's D3D11 composition swapchain directly inside a WinUI 3 SwapChainPanel.
/// </summary>
public sealed partial class VideoView : SwapChainPanel
{
    private readonly Queue<Action<MpvEngine>> _pending = new();
    private MpvEngine? _engine;
    private nint _swapChain;
    private double _lastWidthDip;
    private double _lastHeightDip;
    private double _lastScale = 1.0;
    private DispatcherQueueTimer? _resizeTimer;
    private bool _initAttempted;
    private bool _enabled;
    // A cold MF session must never create the mpv D3D11 device or a swapchain.
    public void EnableMpv(bool enabled)
    {
        _enabled = enabled;
        if (enabled) TryInitializeEngine();
        else
        {
            _pending.Clear();
            DisposeEngine();
        }
    }

    public MpvEngine? Engine => _engine;
    public event Action<MpvEngine>? EngineCreated;
    public event Action<string>? EngineInitFailed;

    public void SetOverrideCursor(Microsoft.UI.Input.InputCursor? cursor)
    {
        ProtectedCursor = cursor;
    }

    public VideoView()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
    }

    public void WithEngine(Action<MpvEngine> action)
    {
        if (!_enabled) return;
        if (_engine is not null)
            action(_engine);
        else
            _pending.Enqueue(action);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TryInitializeEngine();
    }

    private void TryInitializeEngine()
    {
        if (!_enabled || _engine is not null || _initAttempted || !IsLoaded) return;
        if (ActualWidth < 2 || ActualHeight < 2) return;

        _initAttempted = true;
        try
        {
            double scale = XamlRoot?.RasterizationScale ?? 1.0;
            if (scale <= 0) scale = 1.0;
            _lastScale = scale;
            _lastWidthDip = ActualWidth;
            _lastHeightDip = ActualHeight;

            int pxW = Math.Max(1, (int)Math.Round(_lastWidthDip * scale));
            int pxH = Math.Max(1, (int)Math.Round(_lastHeightDip * scale));
            nint hwnd = App.MainWin?.Hwnd ?? 0;

            _engine = new MpvEngine(DispatcherQueue, pxW, pxH, hwnd, AppServices.Settings.Current, OnSwapChainChanged);

            if (XamlRoot is not null)
                XamlRoot.Changed += OnXamlRootChanged;

            _resizeTimer = DispatcherQueue.CreateTimer();
            _resizeTimer.Interval = TimeSpan.FromMilliseconds(32);
            _resizeTimer.IsRepeating = false;
            _resizeTimer.Tick += (_, _) => PushResize();

            while (_pending.Count > 0)
            {
                _pending.Dequeue().Invoke(_engine);
            }

            EngineCreated?.Invoke(_engine);
        }
        catch (Exception ex)
        {
            AppLog.Error("VideoView", "Failed to initialize MpvEngine", ex);
            EngineInitFailed?.Invoke(ex.Message);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DisposeEngine();
    }

    public MpvEngine? DetachEngineForShutdown()
    {
        if (XamlRoot is not null)
            XamlRoot.Changed -= OnXamlRootChanged;

        _resizeTimer?.Stop();
        _resizeTimer = null;

        if (_swapChain != 0)
        {
            SwapChainPanelInterop.SetSwapChain(this, 0);
            _swapChain = 0;
        }

        var engine = _engine;
        _engine = null;
        _initAttempted = false;
        return engine;
    }

    public void DisposeEngine()
    {
        DetachEngineForShutdown()?.Dispose();
    }

    public void RecreateEngine()
    {
        DisposeEngine();
        TryInitializeEngine();
    }

    private void OnSwapChainChanged(nint swapChain)
    {
        if (swapChain == _swapChain) return;
        _swapChain = swapChain;
        SwapChainPanelInterop.SetSwapChain(this, swapChain);
        ClearHdrMetadataIfNeeded();
        ApplyDpiTransform();
    }

    public void ClearHdrMetadataIfNeeded()
    {
        if (_swapChain != 0 &&
            _engine?.InitialHdrStatus.EffectiveMode is HdrOutputMode.KeepDesktopHdr or HdrOutputMode.DolbyVisionTvLed or HdrOutputMode.SdrToneMap)
        {
            SwapChainPanelInterop.ClearHdrMetadata(_swapChain);
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double prevW = _lastWidthDip;
        double prevH = _lastHeightDip;
        _lastWidthDip = e.NewSize.Width;
        _lastHeightDip = e.NewSize.Height;
        if (_engine is null)
        {
            TryInitializeEngine();
            return;
        }

        // Immediate resize on large jumps (fullscreen / maximize / theater toggle) to avoid stretched frames!
        if (Math.Abs(_lastWidthDip - prevW) > 80 || Math.Abs(_lastHeightDip - prevH) > 80)
        {
            _resizeTimer?.Stop();
            PushResize();
        }
        else
        {
            _resizeTimer?.Start();
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (Math.Abs(sender.RasterizationScale - _lastScale) > 0.001)
        {
            _lastScale = sender.RasterizationScale;
            ApplyDpiTransform();
            _resizeTimer?.Start();
        }
    }

    private void PushResize()
    {
        if (_engine is null || _lastWidthDip <= 0 || _lastHeightDip <= 0) return;
        double scale = XamlRoot?.RasterizationScale ?? _lastScale;
        int w = Math.Max(1, (int)Math.Round(_lastWidthDip * scale));
        int h = Math.Max(1, (int)Math.Round(_lastHeightDip * scale));
        _engine.SetOutputSize(w, h);
        ApplyDpiTransform();
    }

    private void ApplyDpiTransform()
    {
        if (_swapChain == 0) return;
        double scale = XamlRoot?.RasterizationScale ?? _lastScale;
        if (scale <= 0) scale = 1.0;
        float inv = (float)(1.0 / scale);
        SwapChainPanelInterop.SetTransform(_swapChain, inv, inv);
    }
}
