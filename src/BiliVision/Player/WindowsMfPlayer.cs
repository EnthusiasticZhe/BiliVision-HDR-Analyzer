using BiliVision.Core.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;
using BiliVision.Core.Playback;

namespace BiliVision.Player;

// One player, one source, one trace file. Never reuse a player between sessions.
public sealed class WindowsMfPlayer : IDisposable
{
    private readonly DispatcherQueue _ui;
    private readonly MediaPlayerElement _element;
    private readonly MediaPlayer _player;
    private readonly MfTraceLog _trace = new();
    private readonly CancellationTokenSource _stop = new();
    private MfSampleSource? _samples;
    private MfSignalMonitor? _monitor;
    public string SignalLabel => _monitor?.Summary ?? (InspectOnly ? "仅检查码流 · 未采集 ETW" : "等待视频源");
    public void Mark(string context)
    {
        _trace.Write($"MARK MF pos={GetCurrentPositionSeconds():F3} {context} plugin={MfTraceLog.PluginPresent} {SampleLabel} {SignalLabel.Replace("\n", " | ")}");
        _monitor?.RefreshDisplay(true);
    }
    private long _lastLog;
    private long _attachedAt;
    private bool _opened;
    private bool _pauseOnOpen;
    private double _rate = 1;
    private double _previous;
    private long _lastMovement = Environment.TickCount64;
    public string LogFile => _trace.FileName;
    public DolbyVisionConfig? Dv => _samples?.Info.Dv;
    public string TypeLabel => _samples?.MediaType ?? "系统自动协商";
    public string SampleLabel => _samples?.Counters ?? (Local ? "本地文件" : "等待输入");
    internal bool IsFramePaused => IsActive && !_disposed && _opened &&
        _player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused;
    internal (SampleTime Time, bool Presented) PausePoint()
    {
        if (!IsFramePaused || _samples == null) throw new InvalidOperationException("请先播放在线 MF 杜比视频");
        long pos=_player.PlaybackSession.Position.Ticks;
        long sub=_monitor?.SubmittedAt(pos) ?? -1;
        var result=_samples.Timeline.Resolve(pos,sub);
        _trace.Write($"Frame anchor clock={pos} ME291={sub} sample={result.Time.Ticks} duration={result.Time.Duration} matched={result.Presented}");
        return result;
    }
    public bool PluginSeen { get; private set; }
    public string Failure { get; private set; } = "";
    public void TraceSession(string context) => _trace.Write(context);
    public bool InspectOnly { get; private set; }
    public bool Local { get; private set; }
    private readonly DispatcherQueueTimer _pollTimer;


    private MediaSource? _activeSource;
    private MediaPlaybackItem? _activeItem;

    private double _lastDurationSec;

    private bool _disposed;

    public bool IsActive { get; private set; }
    public uint VideoWidth { get; private set; }
    public uint VideoHeight { get; private set; }
    public string? ActiveAudioLabel { get; private set; }
    public string? ActiveVideoCodecs { get; private set; }

    public event Action<double, double, double>? PositionUpdated; // posSec, durationSec, bufferedSec
    public event Action<bool, bool>? PlaybackStateChanged;        // isPaused, isBuffering
    public event Action<double, uint, uint>? MediaOpened;
    public event Action? MediaEnded;
    public event Action<string>? MediaFailed;

    public WindowsMfPlayer(DispatcherQueue ui, MediaPlayerElement element)
    {
        _ui = ui;
        _element = element;

        _player = new MediaPlayer
        {
            AutoPlay = false,
            RealTimePlayback = false
        };
        _player.CommandManager.IsEnabled = false;

        _player.MediaOpened += OnMediaOpened;
        _player.MediaEnded += OnMediaEnded;
        _player.MediaFailed += OnMediaFailed;
        _player.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;

        _element.SetMediaPlayer(_player);
        _player.AutoPlay = false;

        _pollTimer = _ui.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromMilliseconds(120);
        _pollTimer.IsRepeating = true;
        _pollTimer.Tick += (_, _) => PollPosition();
    }

    public async Task<bool> LoadAsync(DashVideoStream? video, DashAudioStream? aac,
        double volume, bool muted, double rate, bool paused, string? localPath = null)
    {
        if (_disposed) return false;
        try
        {
            Local = localPath != null;
            _pauseOnOpen = paused;
            _rate = Math.Clamp(rate, 0.25, 4.0);
            _trace.Write($"open inspect={localPath == null && AppServices.Settings.Current.MfInspectOnly} local={Local} qn={video?.Qn} codecs={video?.Codecs} AAC={aac?.Id} rate={_rate} paused={paused}");
            _pollTimer.Start();
            if (localPath != null)
            {
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(localPath);
                if (_disposed) return false;
                _activeSource = MediaSource.CreateFromStorageFile(file);
                ActiveAudioLabel = "文件内音轨";
            }
            else
            {
                var samples = await MfSampleSource.OpenAsync(video!, aac, _trace.Write, _stop.Token);
                if (_disposed) { samples.Dispose(); return false; }
                _samples = samples;
                InspectOnly = AppServices.Settings.Current.MfInspectOnly;
                if (!InspectOnly)
                    _activeSource = MediaSource.CreateFromMediaStreamSource(samples.Stream);
                ActiveAudioLabel = samples.HasAudio ? aac?.DisplayLabel : "无 AAC · 仅视频";
                ActiveVideoCodecs = video!.Codecs;
                VideoWidth = (uint)samples.Info.Width; VideoHeight = (uint)samples.Info.Height;
                _lastDurationSec = samples.Stream.Duration.TotalSeconds;
            }
            if (InspectOnly)
            {
                _trace.Write("INSPECT ONLY: stream descriptor checked. No source attached, no playback.");
                _pollTimer.Stop();
                _trace.EndWatch();
                return true;
            }
            _monitor = new MfSignalMonitor(_trace);
            await _monitor.StartAsync();
            if (_disposed) return false;
            _activeItem = new MediaPlaybackItem(_activeSource!);
            SetVolume(volume); SetMuted(muted);
            IsActive = true;
            _trace.Write("attach source, AutoPlay=false");
            _attachedAt=Environment.TickCount64;
            _player.Source = _activeItem;
            return true;
        }
        catch (Exception e)
        {
            Failure = $"0x{e.HResult:X8} {e.Message}";
            _trace.Write($"open failed {Failure} {e.StackTrace}");
            return false;
        }
    }

    public void SetSubtitleFile(string? vttFilePath)
    {
        if (_disposed || _activeSource is null || _activeItem is null) return;
        try
        {
            for (int i = 0; i < _activeItem.TimedMetadataTracks.Count; i++)
                _activeItem.TimedMetadataTracks.SetPresentationMode((uint)i, TimedMetadataTrackPresentationMode.Disabled);
            _activeItem.TimedMetadataTracksChanged -= OnTimedMetadataTracksChanged;
            _activeSource.ExternalTimedTextSources.Clear();

            if (!string.IsNullOrWhiteSpace(vttFilePath) && File.Exists(vttFilePath))
            {
                var tts = TimedTextSource.CreateFromUri(new Uri(vttFilePath));
                _activeSource.ExternalTimedTextSources.Add(tts);
                _activeItem.TimedMetadataTracksChanged += OnTimedMetadataTracksChanged;
                EnableFirstTimedTextTrack();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("WindowsMfPlayer", $"SetSubtitleFile failed: {ex.Message}");
        }
    }

    private void OnTimedMetadataTracksChanged(MediaPlaybackItem sender, Windows.Foundation.Collections.IVectorChangedEventArgs args)
    {
        _ui.TryEnqueue(EnableFirstTimedTextTrack);
    }

    private void EnableFirstTimedTextTrack()
    {
        if (_disposed || _activeItem is null) return;
        try
        {
            if (_activeItem.TimedMetadataTracks.Count > 0)
                _activeItem.TimedMetadataTracks.SetPresentationMode(0, TimedMetadataTrackPresentationMode.PlatformPresented);
        }
        catch { }
    }

    public void Play()
    {
        if (_disposed || !IsActive) return;
        try { _player.Play(); } catch { }
    }

    public void Pause()
    {
        if (_disposed || !IsActive) return;
        try { _player.Pause(); } catch { }
    }

    public void TogglePause()
    {
        if (_disposed || !IsActive) return;
        try
        {
            if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                _player.Pause();
            else
                _player.Play();
        }
        catch { }
    }

    public void SeekAbsolute(double seconds)
    {
        if (_disposed || !IsActive) return;
        try
        {
            double clamped = Math.Max(0, seconds);
            if (_lastDurationSec > 0)
                clamped = Math.Min(clamped, Math.Max(0, _lastDurationSec - 0.25));
            _monitor?.ResetSubmitted();
            _trace.Write($"seek {clamped:F3}");
            _player.PlaybackSession.Position = TimeSpan.FromSeconds(clamped);
        }
        catch { }
    }

    public void SetVolume(double volumePercent)
    {
        if (_disposed) return;
        try { _player.Volume = Math.Clamp(volumePercent / 100.0, 0.0, 1.0); } catch { }
    }

    public void SetMuted(bool muted)
    {
        if (_disposed) return;
        try { _player.IsMuted = muted; } catch { }
    }

    public void SetSpeed(double speed)
    {
        if (_disposed) return;
        try { _player.PlaybackSession.PlaybackRate = Math.Clamp(speed, 0.25, 4.0); } catch { }
    }

    public double GetCurrentPositionSeconds()
    {
        if (_disposed || !IsActive) return 0;
        try { return _player.PlaybackSession.Position.TotalSeconds; } catch { return 0; }
    }

    private void StopInternal()
    {
        IsActive = false;
        _stop.Cancel();
        try { _pollTimer.Stop(); } catch { }
        try { _player.Pause(); } catch { }
        try { _player.Source = null; } catch { }

        if (_activeItem is not null)
        {
            try { _activeItem.TimedMetadataTracksChanged -= OnTimedMetadataTracksChanged; } catch { }
            _activeItem = null;
        }
        try { _activeSource?.Dispose(); } catch { }
        _activeSource = null;
        _samples?.Dispose();
        _samples = null;

        try { _element.SetMediaPlayer(null); } catch { }
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        _ui.TryEnqueue(() =>
        {
            if (_disposed || !IsActive) return;
            try
            {
                var session = _player.PlaybackSession;
                if (session.NaturalDuration.TotalSeconds > 0.5)
                    _lastDurationSec = session.NaturalDuration.TotalSeconds;
                if (session.NaturalVideoWidth > 0)
                    VideoWidth = session.NaturalVideoWidth;
                if (session.NaturalVideoHeight > 0)
                    VideoHeight = session.NaturalVideoHeight;

                _opened = true;
                PluginSeen |= MfTraceLog.PluginPresent;
                _trace.Write($"MediaOpened {VideoWidth}x{VideoHeight} dur={_lastDurationSec:F2} plugin={MfTraceLog.PluginPresent}");
                try
                {
                    foreach (var track in _activeItem!.VideoTracks)
                    {
                        var ep = track.GetEncodingProperties();
                        _trace.Write("encoded track raw " + MfAttributes.EncodedColor(ep));
                        _trace.Write($"reported track {ep.Subtype} {ep.Width}x{ep.Height} {MfAttributes.ReadBack(ep)}");
                    }
                }
                catch (Exception ex) { _trace.Write($"track inspection hr=0x{ex.HResult:X8}"); }
                if (Math.Abs(_rate - 1) > 0.001) SetSpeed(_rate);
                if (!_pauseOnOpen) _player.Play();
                MediaOpened?.Invoke(_lastDurationSec, VideoWidth, VideoHeight);
            }
            catch (Exception ex)
            {
                _trace.Write($"open handler failed {ex}");
                MediaFailed?.Invoke($"0x{ex.HResult:X8} {ex.Message}");
            }
        });
    }

    private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args)
    {
        if (_disposed) return;
        MediaPlaybackState state;
        try { state = sender.PlaybackState; } catch { return; }
        double pos = 0;
        try { pos = sender.Position.TotalSeconds; } catch { }
        _trace.Write($"State={state} pos={pos:F3} plugin={MfTraceLog.PluginPresent}");
        _ui.TryEnqueue(() =>
        {
            if (_disposed || !IsActive) return;
            PluginSeen |= MfTraceLog.PluginPresent;
            bool paused = state is MediaPlaybackState.Paused or MediaPlaybackState.None;
            bool buffering = state is MediaPlaybackState.Buffering or MediaPlaybackState.Opening;
            PlaybackStateChanged?.Invoke(paused, buffering);
        });
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        _ui.TryEnqueue(() =>
        {
            if (_disposed || !IsActive) return;
            MediaEnded?.Invoke();
        });
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        string detail = $"{args.Error} hr=0x{args.ExtendedErrorCode?.HResult:X8}: {args.ErrorMessage} ({args.ExtendedErrorCode?.Message ?? "no inner"})";
        _trace.Write($"MediaFailed -> {detail}");
        _ui.TryEnqueue(() =>
        {
            if (_disposed || !IsActive) return;
            MediaFailed?.Invoke(detail);
        });
    }

    private void PollPosition()
    {
        if (_disposed) return;
        _trace.Poll(IsActive ? (_opened ? "active" : "opening") : "fetching");
        if (!IsActive) return;
        if (!_opened)
        {
            if (Environment.TickCount64-_attachedAt > 30000)
            {
                _pollTimer.Stop();
                _trace.Write($"open timeout (30 s) plugin={MfTraceLog.PluginPresent} {SampleLabel}");
                MediaFailed?.Invoke("MF 打开超时（30 秒）。");
            }
            return;
        }
        try
        {
            var s = _player.PlaybackSession;
            double pos = s.Position.TotalSeconds;
            double dur = s.NaturalDuration.TotalSeconds > 0.5 ? s.NaturalDuration.TotalSeconds : _lastDurationSec;
            double buffered = 0;
            long now = Environment.TickCount64;
            if (Math.Abs(pos - _previous) > 0.01) { _previous = pos; _lastMovement = now; }
            if (now - _lastLog >= 2000)
            {
                _lastLog = now;
                bool plugin = MfTraceLog.PluginPresent;
                PluginSeen |= plugin;
                string summary = $"{s.PlaybackState} pos={pos:F3} stationaryMs={now - _lastMovement} plugin={plugin} {SampleLabel}";
                _monitor?.RefreshDisplay();
                _trace.Poll(summary);
                _trace.Write(summary);
            }

            if (s.NaturalVideoWidth > 0 && s.NaturalVideoWidth != VideoWidth)
                VideoWidth = s.NaturalVideoWidth;
            if (s.NaturalVideoHeight > 0 && s.NaturalVideoHeight != VideoHeight)
                VideoHeight = s.NaturalVideoHeight;

            PositionUpdated?.Invoke(pos, dur, buffered);
        }
        catch (Exception ex)
        {
            if (Environment.TickCount64 - _lastLog > 2000) { _lastLog = Environment.TickCount64; _trace.Write($"poll failure {ex}"); }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _trace.Write($"disposing {SampleLabel} pluginSeen={PluginSeen}");

        StopInternal();

        try { _player.MediaOpened -= OnMediaOpened; } catch { }
        try { _player.MediaEnded -= OnMediaEnded; } catch { }
        try { _player.MediaFailed -= OnMediaFailed; } catch { }
        try { _player.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged; } catch { }
        try { _player.Dispose(); } catch { }
        _trace.EndWatch();
        if (_monitor != null) _ = _monitor.StopAsync();
        else _trace.Dispose();
    }
}
