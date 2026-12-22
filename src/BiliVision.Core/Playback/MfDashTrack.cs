using System.Net;
using System.Net.Http.Headers;
using BiliVision.Core.Api;

namespace BiliVision.Core.Playback;

public sealed record MfEncodedSample(byte[] Bytes, long Pts, long Dts, long Duration, bool Key, bool Discontinuity, int RpuCount);

public sealed class MfDashTrack : IDisposable
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(4)
    })
    { Timeout = Timeout.InfiniteTimeSpan };
    private readonly string[] _urls;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SidxTable _table = null!;
    private long[] _starts = [];
    private long _origin;
    private int _index = -1, _cursor;
    private bool _discontinuity = true;
    private byte[] _data = [];
    private List<MfPacket> _packets = [];
    private Task<byte[]>? _next;
    private CancellationTokenSource? _prefetch;
    private long _frames, _rpus;
    public long Frames => Interlocked.Read(ref _frames);
    public long Rpus => Interlocked.Read(ref _rpus);
    public long Duration => _starts[^1];
    public MfTrackInfo Info { get; private set; } = null!;
    public (uint Numerator, uint Denominator) FrameRate { get; private set; }
    private MfDashTrack(IEnumerable<string> urls, Action<string> log)
    {
        _urls = urls.ToArray(); _log = log;
    }
    private static long Ticks(long value, uint scale) => checked((long)Math.Round(value * 10000000m / scale));
    public static async Task<MfDashTrack> OpenAsync(IEnumerable<string> urls, string? init, string? index, bool video,
        Action<string> log, CancellationToken ct)
    {
        if (!SidxParser.TryParseByteRange(init, out long start, out long end) ||
           !SidxParser.TryParseByteRange(index, out long ix, out long last) || ix <= end || last - start > 8 * 1024 * 1024)
            throw new InvalidDataException("DASH 初始化段或索引范围无效");
        var track = new MfDashTrack(urls, log);
        try
        {
            var header = await track.GetAsync(start, last, ct).ConfigureAwait(false);
            var t = track.Info = MfFragment.ParseInit(header[..checked((int)(end - start + 1))]);
            if (t.Video != video || video && t.Renderer == null)
                throw new InvalidDataException($"需要单层 HEVC 杜比 P5/P8 和 RPU，实际 {t.Entry} {t.Dv?.ProfileLabel}");
            var table = track._table = SidxParser.Parse(header.AsSpan((int)(ix - start)), last) ?? throw new InvalidDataException("无可用 sidx");
            log($"init entry={t.Entry} id={t.Id} scale={t.Scale} {t.Width}x{t.Height} {t.Dv?.BoxType} {t.Dv?.ProfileLabel} level={t.Dv?.Level} {t.Dv?.LayersSummary} AAC={t.SampleRate}/{t.Channels} segments={table.Segments.Count}");
            if (video) log("container colr " + t.ContainerColor);
            track._starts = new long[table.Segments.Count + 1];
            long sum = 0;
            for (int i = 0; i < table.Segments.Count; i++)
            {
                sum += table.Segments[i].DurationTicks;
                track._starts[i + 1] = Ticks(sum, table.Timescale);
            }
            await track.LoadAsync(0, ct).ConfigureAwait(false);
            track._origin = track._packets.Min(p => p.Pts);
            if (video)
            {
                if (!track._packets[0].Key) throw new InvalidDataException("首段缺少独立解码帧");
                track.FrameRate = (t.Scale, (uint)track._packets.GroupBy(p => p.Duration).MaxBy(g => g.Count())!.Key);
                int count = 0;
                foreach (var pkt in track._packets.Take(16))
                {
                    MfFragment.AnnexB(track._data.AsSpan(pkt.Offset, pkt.Size), t, pkt.Key, out int n);
                    count += n;
                }
                log($"sample probe RPU NAL62={count} fps={track.FrameRate.Numerator}/{track.FrameRate.Denominator} firstPTS={track._origin}");
                if (count == 0) throw new InvalidDataException("前 16 个视频样本未发现 RPU，停止 MF 测试");
            }
            return track;
        }
        catch { track.Dispose(); throw; }
    }

    private async Task<byte[]> GetAsync(long start, long end, CancellationToken ct)
    {
        if (start < 0 || end < start || end - start >= 96L * 1024 * 1024) throw new InvalidDataException("分段大小超限");
        int size = checked((int)(end - start + 1));
        foreach (var url in _urls)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", BiliClient.DefaultUserAgent);
                request.Headers.Referrer = new Uri("https://www.bilibili.com/");
                request.Headers.Range = new RangeHeaderValue(start, end);
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                var cr = response.Content.Headers.ContentRange;
                if (response.StatusCode != HttpStatusCode.PartialContent || cr?.From != start || cr.To != end || cr.Unit != "bytes" ||
                   response.Content.Headers.ContentLength is long len && len != size)
                    throw new InvalidDataException($"range mismatch HTTP {(int)response.StatusCode} {cr}");
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                var bytes = GC.AllocateUninitializedArray<byte>(size);
                await stream.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
                if (await stream.ReadAsync(new byte[1], timeout.Token).ConfigureAwait(false) != 0) throw new InvalidDataException("oversize response");
                return bytes;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && !_stop.IsCancellationRequested)
            {
                _log($"range {start}-{end} failed {e.GetType().Name} hr=0x{e.HResult:X8} {(e is InvalidDataException ? e.Message : "")}");
            }
        }
        throw new IOException($"CDN 未返回完整分段 {start}-{end}");
    }

    private Task<byte[]> Fetch(int index, CancellationToken ct)
    {
        var seg = _table.Segments[index];
        return GetAsync(seg.StartByte, seg.EndByte, ct);
    }
    private void ClearNext()
    {
        _prefetch?.Cancel(); _prefetch?.Dispose(); _prefetch = null;
        if (_next != null) _ = _next.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        _next = null;
    }
    private async Task LoadAsync(int index, CancellationToken ct)
    {
        if (index == _index) return;
        byte[] bytes;
        if (index == _index + 1 && _next != null)
            bytes = await _next.WaitAsync(ct).ConfigureAwait(false);
        else
        {
            ClearNext();
            bytes = await Fetch(index, ct).ConfigureAwait(false);
        }
        ClearNext();
        var packets = MfFragment.ReadPackets(bytes, _table.Segments[index].StartByte, Info);
        _data = bytes; _packets = packets; _cursor = 0; _index = index;
        _log($"seg={index + 1} bytes={bytes.Length} samples={packets.Count} pts={packets[0].Pts} dts={packets[0].Dts} key={packets[0].Key}");
    }
    public async Task<long> SeekAsync(long target, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int index = Array.BinarySearch(_starts, Math.Max(0, target));
            index = Math.Clamp(index < 0 ? ~index - 1 : index, 0, _starts.Length - 2);
            await LoadAsync(index, ct).ConfigureAwait(false);
            if (Info.Video)
            {
                while (!_packets[0].Key && index > 0) await LoadAsync(--index, ct).ConfigureAwait(false);
                _cursor = _packets.FindLastIndex(x => x.Key && Ticks(x.Pts - _origin, Info.Scale) <= target);
                if (_cursor < 0) _cursor = 0;
            }
            else
            {
                _cursor = _packets.FindIndex(x => Ticks(x.Pts + x.Duration - _origin, Info.Scale) > target);
                if (_cursor < 0) _cursor = _packets.Count - 1;
            }
            _discontinuity = true;
            return Math.Max(0, Ticks(_packets[_cursor].Pts - _origin, Info.Scale));
        }
        finally { _gate.Release(); }
    }
    public async Task<MfEncodedSample?> ReadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cursor == _packets.Count)
            {
                if (_index + 1 >= _table.Segments.Count) return null;
                await LoadAsync(_index + 1, ct).ConfigureAwait(false);
            }
            if (_next == null && _index + 1 < _table.Segments.Count)
            {
                _prefetch = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                _next = Fetch(_index + 1, _prefetch.Token);
            }
            var p = _packets[_cursor++];
            int rpus = 0;
            var bytes = Info.Video ? MfFragment.AnnexB(_data.AsSpan(p.Offset, p.Size), Info, p.Key, out rpus) : _data[p.Offset..(p.Offset + p.Size)];
            Interlocked.Increment(ref _frames); Interlocked.Add(ref _rpus, rpus);
            bool disc = _discontinuity; _discontinuity = false;
            return new(bytes, Math.Max(0, Ticks(p.Pts - _origin, Info.Scale)), Ticks(p.Dts - _origin, Info.Scale),
                Ticks(p.Duration, Info.Scale), p.Key, disc, rpus);
        }
        finally { _gate.Release(); }
    }
    public void Dispose()
    {
        _stop.Cancel();
        if (_gate.Wait(0)) { try { ClearNext(); } finally { _gate.Release(); } }
    }
}
