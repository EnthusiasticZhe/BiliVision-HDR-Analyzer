using System.Runtime.InteropServices.WindowsRuntime;
using BiliVision.Core.Models;
using BiliVision.Core.Playback;
using Windows.Media.Core;
using Windows.Media.MediaProperties;

namespace BiliVision.Player;

// Native WinRT MediaStreamSource supplies compressed access units to the system MF pipeline.
// Only the ISO-BMFF demuxer / network reader is managed. There is no frame server or custom GPU rendering.
internal sealed class MfSampleSource : IDisposable
{
    private readonly MfDashTrack _video;
    private readonly MfDashTrack? _audio;
    private readonly CancellationTokenSource _stop = new();
    private readonly Action<string> _log;
    private int _failed, _closed;
    public MediaStreamSource Stream { get; }
    internal FrameTimeline Timeline { get; } = new();
    public bool HasAudio => _audio != null;
    public MfTrackInfo Info => _video.Info;
    public string Counters => $"HEVC={_video.Frames} RPU={_video.Rpus} AAC={_audio?.Frames ?? 0}";
    public string MediaType { get; }
    public static async Task<MfSampleSource> OpenAsync(DashVideoStream v, DashAudioStream? a, Action<string> log, CancellationToken ct)
    {
        var video = await MfDashTrack.OpenAsync(v.AllUrls(), v.InitializationRange, v.IndexRange, true, s => log("V " + s), ct).ConfigureAwait(false);
        MfDashTrack? audio = null;
        try
        {
            if (a != null)
            {
                try { audio = await MfDashTrack.OpenAsync(a.AllUrls(), a.InitializationRange, a.IndexRange, false, s => log("A " + s), ct).ConfigureAwait(false); }
                catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException)
                {
                    log($"AAC unavailable, video only: 0x{e.HResult:X8} {e.Message}");
                }
            }
            ct.ThrowIfCancellationRequested();
            return new MfSampleSource(video, audio, log);
        }
        catch { video.Dispose(); audio?.Dispose(); throw; }
    }
    private MfSampleSource(MfDashTrack video, MfDashTrack? audio, Action<string> log)
    {
        _video = video; _audio = audio; _log = log;
        var t = video.Info;
        var props = MfAttributes.Video((uint)t.Width, (uint)t.Height, video.FrameRate.Numerator, video.FrameRate.Denominator, t.Renderer!);
        var vd = new VideoStreamDescriptor(props);
        MediaType = MfAttributes.ReadBack(vd.EncodingProperties);
        _log($"input IMFMediaType {MediaType} size={t.Width}x{t.Height} AnnexB");
        if (MediaType != $"profile={t.Renderer} NAL=62 order=1") throw new InvalidOperationException("MF 视频输入属性校验失败");
        if (audio == null) Stream = new MediaStreamSource(vd);
        else
        {
            var ai = audio.Info;
            var ap = AudioEncodingProperties.CreateAac((uint)ai.SampleRate, (uint)ai.Channels, 192000);
            byte[] userData = new byte[12 + ai.AudioConfig.Length];
            userData[2] = 0xfe; // HEAACWAVEINFO, raw AAC-LC followed by AudioSpecificConfig
            ai.AudioConfig.CopyTo(userData, 12);
            ap.SetFormatUserData(userData);
            Stream = new MediaStreamSource(vd, new AudioStreamDescriptor(ap));
        }
        Stream.Duration = TimeSpan.FromTicks(video.Duration);
        Stream.CanSeek = true;
        Stream.BufferTime = TimeSpan.FromMilliseconds(800);
        Stream.Starting += Starting;
        Stream.SampleRequested += Requested;
        Stream.Closed += Closed;
    }
    private async void Starting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
    {
        MediaStreamSourceStartingRequestDeferral? d = null;
        try
        {
            var req = args.Request;
            if (req.StartPosition is not TimeSpan pos) return; // resume at the current cursor
            d = req.GetDeferral();
            var actual = await _video.SeekAsync(pos.Ticks, _stop.Token).ConfigureAwait(false);
            if (_audio != null) await _audio.SeekAsync(actual, _stop.Token).ConfigureAwait(false);
            req.SetActualStartPosition(TimeSpan.FromTicks(actual));
            _log($"start target={pos.TotalSeconds:F3} actual={TimeSpan.FromTicks(actual).TotalSeconds:F3}");
        }
        catch (Exception e) { Fail(e); }
        finally { try { d?.Complete(); } catch (Exception e) { Fail(e); } }
    }
    private async void Requested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        MediaStreamSourceSampleRequestDeferral? d = null;
        try
        {
            var req = args.Request;
            d = req.GetDeferral();
            var track = req.StreamDescriptor is VideoStreamDescriptor ? _video : _audio!;
            var p = await track.ReadAsync(_stop.Token).ConfigureAwait(false);
            if (p == null) { _log($"end of samples {track.Info.Entry} {Counters}"); return; }
            _stop.Token.ThrowIfCancellationRequested();
            var sample = MediaStreamSample.CreateFromBuffer(p.Bytes.AsBuffer(), TimeSpan.FromTicks(p.Pts));
            sample.Duration = TimeSpan.FromTicks(p.Duration);
            sample.DecodeTimestamp = TimeSpan.FromTicks(p.Dts);
            sample.KeyFrame = p.Key;
            sample.Discontinuous = p.Discontinuity;
            if (track == _video) Timeline.Add(p.Pts, p.Duration, p.Discontinuity);
            req.Sample = sample;
            if (track.Frames == 1 || p.Discontinuity)
                _log($"sample {track.Info.Entry} pts={p.Pts} dts={p.Dts} key={p.Key} RPU={p.RpuCount} bytes={p.Bytes.Length}");
        }
        catch (Exception e) { Fail(e); }
        finally { try { d?.Complete(); } catch (Exception e) { Fail(e); } }
    }
    private void Fail(Exception e)
    {
        if (_stop.IsCancellationRequested || Interlocked.Exchange(ref _failed, 1) != 0) return;
        _log($"sample error 0x{e.HResult:X8} {e}");
        try { Stream.NotifyError(MediaStreamSourceErrorStatus.Other); } catch { }
    }
    private void Closed(MediaStreamSource sender, MediaStreamSourceClosedEventArgs args)
    {
        try { _log($"closed {args.Request.Reason} {Counters}"); } catch { }
        Dispose();
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _stop.Cancel();
        _video.Dispose(); _audio?.Dispose();
        try { Stream.Starting -= Starting; Stream.SampleRequested -= Requested; Stream.Closed -= Closed; } catch { }
    }
}
