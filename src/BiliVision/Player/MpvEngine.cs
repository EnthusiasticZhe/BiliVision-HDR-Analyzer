using System.Globalization;
using System.Runtime.InteropServices;
using BiliVision.Core.Api;
using BiliVision.Core.Settings;
using BiliVision.Interop;
using Microsoft.UI.Dispatching;

namespace BiliVision.Player;

public sealed record MpvEndFileEvent(bool IsError, int ErrorCode, bool IsEof);

public sealed unsafe partial class MpvEngine : IDisposable
{
    private readonly DispatcherQueue _ui;
    private readonly nint _handle;
    private readonly Thread _eventThread;
    private readonly HashSet<string> _observed = new(StringComparer.Ordinal);
    private readonly Action<nint> _onSwapChainChanged;
    private ulong _nextObserveId = 1;
    private volatile bool _disposed;
    private volatile bool _aoFallbackTried;

    public HdrStatusSnapshot InitialHdrStatus { get; }
    public bool IsExclusiveFullscreen { get; }

    public event Action<string, object?>? PropertyChanged;
    public event Action? FileLoaded;
    public event Action? PlaybackRestart;
    public event Action<MpvEndFileEvent>? EndFile;
    public event Action<string>? LogError;
    public event Action<string>? ExternalFileOpenFailed;
    public event Action? ShutdownRequested;

    public MpvEngine(
        DispatcherQueue ui,
        int initialWidth,
        int initialHeight,
        nint hostHwnd,
        AppSettings settings,
        Action<nint> onSwapChainChanged,
        bool exclusiveFullscreen = false,
        HdrOutputMode? hdrModeOverride = null)
    {
        _ui = ui;
        _onSwapChainChanged = onSwapChainChanged;
        IsExclusiveFullscreen = exclusiveFullscreen;
        _handle = LibMpv.mpv_create();
        if (_handle == 0)
            throw new InvalidOperationException("mpv_create() returned null. Ensure libmpv-2.dll is present.");

        // Core D3D11 output for WinUI 3 SwapChainPanel composition OR in-app D3D11 exclusive fullscreen
        Option("config", "no");
        Option("terminal", "no");
        Option("vo", "gpu-next");
        Option("gpu-context", "d3d11");
        Option("hwdec", settings.HardwareDecoding);
        Option("force-window", "immediate");
        Option("idle", "yes");
        Option("keep-open", "yes");

        if (exclusiveFullscreen)
        {
            Option("d3d11-output-mode", "window");
            Option("d3d11-exclusive-fs", "yes");
            Option("d3d11-flip", "yes");
            Option("fullscreen", "yes");
            Option("ontop", "yes");
            Option("osc", "yes");
            Option("osd-level", "1");
            Option("osd-duration", "2000");
            Option("input-default-bindings", "yes");
            Option("input-vo-keyboard", "yes");
            Option("cursor-autohide", "1500");
        }
        else
        {
            Option("d3d11-output-mode", "composition");
            Option("d3d11-composition-size", $"{Math.Max(1, initialWidth)}x{Math.Max(1, initialHeight)}");
            Option("osc", "no");
            Option("osd-level", "0");
            Option("osd-bar", "no");
            Option("input-default-bindings", "no");
            Option("input-vo-keyboard", "no");
            Option("cursor-autohide", "no");
        }

        // Network & Bilibili CDN compatibility
        Option("cache", "yes");
        Option("demuxer-max-bytes", "150MiB");
        Option("demuxer-max-back-bytes", "50MiB");
        Option("demuxer-readahead-secs", "30");
        // Keyframe seeks + disabling seekable cache range-stitching prevent FFmpeg mov/fMP4
        // linear moof-by-moof HTTP scans when seeking backward/forward after history resume,
        // and eliminate open-GOP HEVC RPS decode error bursts.
        Option("demuxer-seekable-cache", "no");
        Option("hr-seek", "no");
        Option("user-agent", BiliClient.DefaultUserAgent);
        Option("referrer", "https://www.bilibili.com/");
        Option("network-timeout", "10");
        // Let FFmpeg transparently reconnect dropped / stalled CDN connections (common on Range seeks)
        int lavfRes = LibMpv.mpv_set_option_string(_handle, "stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=4");
        if (lavfRes < 0) AppLog.Warn("MpvEngine", $"stream-lavf-o not applied: {LibMpv.ErrorString(lavfRes)}");

        // Configure HDR / Dolby Vision & Audio options BEFORE mpv_initialize so swapchain is created with final format
        InitialHdrStatus = HdrController.ConfigurePreInitOptions(_handle, hostHwnd, settings, hdrModeOverride);

        Option("ao", "wasapi");
        Option("audio-client-name", "BiliVision.HDRAnalyzer");
        Option("audio-channels", "auto-safe");
        Option("audio-buffer", "0.4");
        Option("audio-wait-open", "0.5");
        Option("media-controls", "yes");
        Option("volume", settings.Volume.ToString("F0", CultureInfo.InvariantCulture));
        Option("speed", settings.PlaybackSpeed.ToString("F2", CultureInfo.InvariantCulture));

        MpvException.ThrowIfError(LibMpv.mpv_request_log_messages(_handle, "warn"), "mpv_request_log_messages");
        MpvException.ThrowIfError(LibMpv.mpv_initialize(_handle), "mpv_initialize");
        AppLog.Info("MpvEngine", $"mpv_initialize ok exclusive={exclusiveFullscreen} size={initialWidth}x{initialHeight}");

        if (exclusiveFullscreen)
            Observe("fullscreen", MpvFormat.Flag);
        else
            Observe("display-swapchain", MpvFormat.Int64);

        Observe("time-pos", MpvFormat.Double);
        Observe("duration", MpvFormat.Double);
        Observe("pause", MpvFormat.Flag);
        Observe("core-idle", MpvFormat.Flag);
        Observe("eof-reached", MpvFormat.Flag);
        Observe("cache-buffering-state", MpvFormat.Int64);
        Observe("demuxer-cache-duration", MpvFormat.Double);
        Observe("video-params/w", MpvFormat.Int64);
        Observe("video-params/h", MpvFormat.Int64);
        Observe("video-params/pixelformat", MpvFormat.String);
        Observe("video-params/hw-pixelformat", MpvFormat.String);
        Observe("video-params/primaries", MpvFormat.String);
        Observe("video-params/gamma", MpvFormat.String);
        Observe("video-params/colormatrix", MpvFormat.String);
        Observe("video-params/sig-peak", MpvFormat.Double);
        Observe("video-codec", MpvFormat.String);
        Observe("hwdec-current", MpvFormat.String);
        Observe("audio-codec-name", MpvFormat.String);
        Observe("estimated-vf-fps", MpvFormat.Double);
        Observe("frame-drop-count", MpvFormat.Int64);
        Observe("video-bitrate", MpvFormat.Double);
        Observe("audio-bitrate", MpvFormat.Double);

        // Query initial swapchain immediately so VideoView binds without waiting for a property change
        if (!exclusiveFullscreen)
        {
            long initialSwap = 0;
            if (LibMpv.mpv_get_property(_handle, "display-swapchain", MpvFormat.Int64, &initialSwap) >= 0 && initialSwap != 0)
            {
                nint ptr = (nint)initialSwap;
                Marshal.AddRef(ptr);
                try { _onSwapChainChanged(ptr); }
                finally { Marshal.Release(ptr); }
            }
        }

        _eventThread = new Thread(EventLoop) { Name = "BiliVision-MpvEvents", IsBackground = true };
        _eventThread.Start();
    }

    private void Option(string name, string value)
        => MpvException.ThrowIfError(LibMpv.mpv_set_option_string(_handle, name, value), $"option {name}");

    internal void Observe(string name, MpvFormat format)
    {
        lock (_observed)
        {
            if (!_observed.Add(name)) return;
        }
        MpvException.ThrowIfError(LibMpv.mpv_observe_property(_handle, _nextObserveId++, name, format), $"observe {name}");
    }

    public void SetProperty(string name, string value)
    {
        if (_disposed) return;
        MpvException.ThrowIfError(LibMpv.mpv_set_property_string(_handle, name, value), $"set {name}");
    }

    public void TrySetProperty(string name, string value)
    {
        if (_disposed) return;
        int r = LibMpv.mpv_set_property_string(_handle, name, value);
        if (r < 0)
            AppLog.Warn("MpvEngine", $"TrySetProperty({name}={value}) -> {LibMpv.ErrorString(r)}");
    }

    public void SetProperty(string name, double value)
    {
        if (_disposed) return;
        LibMpv.mpv_set_property(_handle, name, MpvFormat.Double, &value);
    }

    public void SetProperty(string name, bool value)
    {
        if (_disposed) return;
        int flag = value ? 1 : 0;
        LibMpv.mpv_set_property(_handle, name, MpvFormat.Flag, &flag);
    }

    public string? GetPropertyString(string name)
    {
        if (_disposed) return null;
        return LibMpv.GetPropertyString(_handle, name);
    }

    public void SetOutputSize(int widthPx, int heightPx)
    {
        if (_disposed) return;
        TrySetProperty("d3d11-composition-size", $"{Math.Max(1, widthPx)}x{Math.Max(1, heightPx)}");
    }

    public void LoadDashStream(string videoUrl, string? audioUrl, double? startSeconds = null)
    {
        if (_disposed) return;
        int afRes = !string.IsNullOrWhiteSpace(audioUrl)
            ? LibMpv.SetStringArrayProperty(_handle, "audio-files", [audioUrl])
            : LibMpv.SetStringArrayProperty(_handle, "audio-files", []);

        SetProperty("start", startSeconds is > 0.5 ? startSeconds.Value.ToString("F2", CultureInfo.InvariantCulture) : "none");
        SetProperty("pause", false);
        int lfRes = LibMpv.Command(_handle, "loadfile", videoUrl, "replace");
        AppLog.Info("MpvEngine", $"LoadDashStream audioFilesRes={afRes} loadfileRes={lfRes} start={startSeconds}");
        MpvException.ThrowIfError(lfRes, "loadfile dash");
    }

    public void LoadSingleStream(string url, double? startSeconds = null)
    {
        if (_disposed) return;
        LibMpv.SetStringArrayProperty(_handle, "audio-files", []);
        SetProperty("start", startSeconds is > 0.5 ? startSeconds.Value.ToString("F2", CultureInfo.InvariantCulture) : "none");
        SetProperty("pause", false);
        int lfRes = LibMpv.Command(_handle, "loadfile", url, "replace");
        AppLog.Info("MpvEngine", $"LoadSingleStream loadfileRes={lfRes}");
        MpvException.ThrowIfError(lfRes, "loadfile single");
    }

    public void Stop()
    {
        if (_disposed) return;
        LibMpv.Command(_handle, "stop");
    }

    public void ReloadAudio()
    {
        if (_disposed) return;
        LibMpv.Command(_handle, "ao-reload");
    }

    public void TogglePause()
    {
        if (_disposed) return;
        LibMpv.Command(_handle, "cycle", "pause");
    }

    public void SeekAbsolute(double seconds)
    {
        if (_disposed) return;
        LibMpv.Command(_handle, "seek", Math.Max(0, seconds).ToString("F2", CultureInfo.InvariantCulture), "absolute+keyframes");
    }

    public void AddAudioTrack(string url)
    {
        if (_disposed || string.IsNullOrWhiteSpace(url)) return;
        int r = LibMpv.Command(_handle, "audio-add", url, "select");
        AppLog.Info("MpvEngine", $"audio-add res={r}");
        if (r < 0)
            AppLog.Warn("MpvEngine", $"audio-add failed: {LibMpv.ErrorString(r)}");
    }

    public void SeekRelative(double deltaSeconds)
    {
        if (_disposed) return;
        LibMpv.Command(_handle, "seek", deltaSeconds.ToString("F2", CultureInfo.InvariantCulture), "relative");
    }

    public void AddSubtitle(string fileOrUrl, string title)
    {
        if (_disposed) return;
        int r = LibMpv.Command(_handle, "sub-add", fileOrUrl, "select", title);
        if (r < 0)
            AppLog.Warn("MpvEngine", $"sub-add failed: {LibMpv.ErrorString(r)}");
    }

    public void ClearSubtitles()
    {
        if (_disposed) return;
        TrySetProperty("sid", "no");
    }

    public void SetMediaTitle(string title)
    {
        if (_disposed) return;
        TrySetProperty("force-media-title", title);
    }

    /// <summary>
    /// Marshals an event to the UI thread. Exceptions must never escape a DispatcherQueue callback
    /// (WinUI 3 turns them into a 0xc000027b fail-fast), so every handler is guarded and logged.
    /// </summary>
    private void Post(string tag, Action action)
    {
        _ui.TryEnqueue(() =>
        {
            if (_disposed) return;
            try { action(); }
            catch (Exception ex) { AppLog.Error("MpvEngine", $"UI handler '{tag}' failed", ex); }
        });
    }

    private void EventLoop()
    {
        while (!_disposed)
        {
            MpvEvent* ev = LibMpv.mpv_wait_event(_handle, 0.5);
            if (ev == null) continue;

            switch (ev->EventId)
            {
                case MpvEventId.None:
                    continue;
                case MpvEventId.Shutdown:
                    _ui.TryEnqueue(() => { if (!_disposed) ShutdownRequested?.Invoke(); });
                    return;
                case MpvEventId.PropertyChange:
                {
                    var prop = *(MpvEventProperty*)ev->Data;
                    string? name = Marshal.PtrToStringUTF8(prop.Name);
                    if (string.IsNullOrEmpty(name)) break;
                    object? val = ReadPropertyValue(prop);
                    if (name == "display-swapchain")
                    {
                        nint ptr = val is long l ? (nint)l : 0;
                        // Hold COM reference across thread boundary so mpv cannot destroy it before UI consumes it
                        if (ptr != 0) Marshal.AddRef(ptr);
                        bool queued = _ui.TryEnqueue(() =>
                        {
                            try
                            {
                                if (!_disposed) _onSwapChainChanged(ptr);
                            }
                            catch (Exception ex)
                            {
                                AppLog.Error("MpvEngine", "SwapChain bind failed", ex);
                            }
                            finally
                            {
                                if (ptr != 0) Marshal.Release(ptr);
                            }
                        });
                        if (!queued && ptr != 0) Marshal.Release(ptr);
                    }
                    else
                    {
                        Post(name, () => PropertyChanged?.Invoke(name, val));
                    }
                    break;
                }
                case MpvEventId.FileLoaded:
                    AppLog.Info("MpvEngine", "Event FileLoaded");
                    TrySetProperty("start", "none");
                    Post("FileLoaded", () => FileLoaded?.Invoke());
                    break;
                case MpvEventId.PlaybackRestart:
                {
                    string aoFmt = LibMpv.GetPropertyString(_handle, "audio-out-params/format") ?? "?";
                    string aoRate = LibMpv.GetPropertyString(_handle, "audio-out-params/samplerate") ?? "?";
                    string aoCh = LibMpv.GetPropertyString(_handle, "audio-out-params/channels") ?? "?";
                    string spd = LibMpv.GetPropertyString(_handle, "speed") ?? "?";
                    AppLog.Info("MpvEngine", $"Event PlaybackRestart ao={aoFmt}/{aoRate}Hz/{aoCh} speed={spd}");
                    Post("PlaybackRestart", () => PlaybackRestart?.Invoke());
                    break;
                }
                case MpvEventId.EndFile:
                {
                    var ef = *(MpvEventEndFile*)ev->Data;
                    AppLog.Info("MpvEngine", $"Event EndFile reason={ef.Reason} err={ef.Error} ({LibMpv.ErrorString(ef.Error)})");
                    var info = new MpvEndFileEvent(ef.Reason == 4, ef.Error, ef.Reason == 0);
                    Post("EndFile", () => EndFile?.Invoke(info));
                    break;
                }
                case MpvEventId.LogMessage:
                {
                    var log = *(MpvEventLogMessage*)ev->Data;
                    string? lvl = Marshal.PtrToStringUTF8(log.Level);
                    string? prefix = Marshal.PtrToStringUTF8(log.Prefix);
                    string? text = Marshal.PtrToStringUTF8(log.Text)?.TrimEnd();
                    if (string.IsNullOrWhiteSpace(text)) break;

                    // Composition mode always logs this harmless DXGI output query message because mpv has no HWND
                    if (text.Contains("Failed to query swap chain's output information", StringComparison.Ordinal))
                        break;
                    if (text.Contains("Multiple Dolby Vision RPUs", StringComparison.Ordinal))
                        break;
                    // WASAPI exclusive mode retries automatically with driver-aligned buffer size
                    if (text.Contains("AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED", StringComparison.Ordinal))
                    {
                        AppLog.Warn("mpv", $"[{prefix}] {text}");
                        break;
                    }
                    // If WASAPI rejects S/PDIF bitstream on the current endpoint, fall back cleanly to PCM once
                    if (text.Contains("Failed to initialize audio driver 'wasapi'", StringComparison.Ordinal) ||
                        text.Contains("Received failure from audio thread", StringComparison.Ordinal))
                    {
                        AppLog.Warn("mpv", $"[{prefix}] {text}");
                        if (!_aoFallbackTried)
                        {
                            _aoFallbackTried = true;
                            AppLog.Info("MpvEngine", "Falling back to WASAPI shared PCM (disabling audio-spdif/exclusive)");
                            TrySetProperty("audio-spdif", "");
                            TrySetProperty("audio-exclusive", "no");
                            LibMpv.Command(_handle, "ao-reload");
                        }
                        break;
                    }
                    // Harmless AO driver fallback probe noise (e.g. when S/PDIF bitstream falls back to PCM)
                    if (prefix is "ao/openal" or "ao/sdl" ||
                        text.Contains("Failed to initialize audio driver 'openal'", StringComparison.Ordinal) ||
                        text.Contains("Failed to initialize audio driver 'sdl'", StringComparison.Ordinal))
                    {
                        AppLog.Warn("mpv", $"[{prefix}] {text}");
                        break;
                    }
                    // External audio/subtitle open failure (e.g. dead Bilibili MCDN/PCDN node): notify PlayerPage
                    // so it can silently fail over to a backup UPOS CDN URL without dumping raw URLs in the UI.
                    const string ExtOpenPrefix = "Can not open external file ";
                    if (prefix == "cplayer" && text.StartsWith(ExtOpenPrefix, StringComparison.Ordinal))
                    {
                        string failedUrl = text[ExtOpenPrefix.Length..].Trim().TrimEnd('.');
                        AppLog.Warn("mpv", $"[{prefix}] {text}");
                        Post("ExternalFileOpenFailed", () => ExternalFileOpenFailed?.Invoke(failedUrl));
                        break;
                    }
                    // Recoverable transient FFmpeg decoder/demuxer frame errors (e.g. HEVC open-GOP RPS on seek)
                    if (prefix is "ffmpeg/video" or "ffmpeg/audio" or "ffmpeg/demuxer" && lvl != "fatal")
                    {
                        AppLog.Warn("mpv", $"[{prefix}] {text}");
                        break;
                    }
                    // Transient network/stream open errors are handled via EndFile / ExternalFileOpenFailed / stall retry
                    if (prefix is "curl" or "stream" && lvl != "fatal")
                    {
                        AppLog.Warn("mpv", $"[{prefix}] {text}");
                        break;
                    }

                    if (lvl is "error" or "fatal")
                    {
                        AppLog.Error("mpv", $"[{prefix}] {text}");
                        Post("LogError", () => LogError?.Invoke($"[{prefix}] {text}"));
                    }
                    else if (lvl == "warn")
                    {
                        AppLog.Warn("mpv", $"[{prefix}] {text}");
                    }
                    break;
                }
            }
        }
    }

    private static object? ReadPropertyValue(MpvEventProperty prop)
    {
        if (prop.Data == 0) return null;
        return prop.Format switch
        {
            MpvFormat.Flag => *(int*)prop.Data != 0,
            MpvFormat.Int64 => *(long*)prop.Data,
            MpvFormat.Double => *(double*)prop.Data,
            MpvFormat.String => Marshal.PtrToStringUTF8(*(nint*)prop.Data),
            _ => null
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AppLog.Info("MpvEngine", "Disposing MpvEngine...");
        LibMpv.mpv_wakeup(_handle);
        if (_eventThread.IsAlive)
            _eventThread.Join(1500);
        LibMpv.mpv_terminate_destroy(_handle);
        AppLog.Info("MpvEngine", "MpvEngine disposed.");
    }
}

public sealed partial class MpvEngine
{
    // Explicit exact overrides the ordinary keyframe seek only for this command.
    internal async Task SeekAnalysisFrameAsync(double seconds)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(MpvEngine));
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ready() => signal.TrySetResult();
        SetProperty("pause", true);
        PlaybackRestart += Ready;
        try
        {
            int rc=LibMpv.Command(_handle, "seek", Math.Max(0,seconds).ToString("F7",CultureInfo.InvariantCulture), "absolute+exact");
            if (rc < 0) throw new InvalidOperationException(LibMpv.ErrorString(rc));
            await signal.Task.WaitAsync(TimeSpan.FromSeconds(14));
        }
        finally { PlaybackRestart -= Ready; }
    }
    internal double AnalysisPosition()
    {
        if (_disposed || GetPropertyString("pause")!="yes" || GetPropertyString("seeking")=="yes" ||
            !double.TryParse(GetPropertyString("time-pos"),NumberStyles.Float,CultureInfo.InvariantCulture,out double pos) ||
            !double.IsFinite(pos))
            throw new InvalidOperationException("mpv 尚未稳定暂停，请稍后重试");
        return pos;
    }

}
