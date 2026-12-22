using System.Net;
using System.Net.Sockets;
using System.Text;
using BiliVision.Core.Api;
using BiliVision.Core.Models;
using BiliVision.Core.Playback;

namespace BiliVision.Player;

/// <summary>
/// Lightweight in-process localhost HTTP server that pre-parses Bilibili DASH sidx tables,
/// serves a SegmentTemplate+SegmentTimeline MPD manifest, and serves discrete HTTP 200
/// initialization & media segments by translating each segment number into a Bilibili CDN
/// Range fetch (with Referer, User-Agent, and backup CDN failover).
/// </summary>
public sealed class LocalDashProxy : IDisposable
{
    private sealed record TrackState(
        IReadOnlyList<string> Urls,
        string MimeType,
        byte[] InitBytes,
        IReadOnlyList<SidxSegment> Segments);

    private sealed record DashSession(
        string Id,
        byte[] MpdBytes,
        TrackState? VideoTrack,
        TrackState? AudioTrack,
        IReadOnlyList<string> FallbackVideoUrls,
        IReadOnlyList<string> FallbackAudioUrls,
        string FallbackVideoMime,
        string FallbackAudioMime);

    private readonly HttpListener _listener;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly int _port;
    private volatile DashSession? _session;
    private volatile bool _disposed;

    public LocalDashProxy()
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            MaxConnectionsPerServer = 8,
            AllowAutoRedirect = true
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        (_listener, _port) = StartListenerOnFreePort();
        _acceptLoop = Task.Run(AcceptLoopAsync);
        AppLog.Info("LocalDashProxy", $"Listening on http://127.0.0.1:{_port}/");
    }

    public async Task<Uri> RegisterSessionAsync(DashVideoStream video, DashAudioStream? audio, long durationMs, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string id = Guid.NewGuid().ToString("N")[..12];
        string baseOrigin = $"http://127.0.0.1:{_port}/{id}";

        var videoUrls = video.AllUrls().ToList();
        var audioUrls = audio?.AllUrls().ToList() ?? [];
        string videoMime = CleanMime(video.MimeType, "video/mp4");
        string audioMime = CleanMime(audio?.MimeType, "audio/mp4");

        // Clean path: parse full SidxTable for video & audio in parallel (~1.5 KB each, ~40 ms total)
        var vTask = FetchInitAndSidxAsync(videoUrls, video.InitializationRange, video.IndexRange, ct);
        var aTask = audio is not null
            ? FetchInitAndSidxAsync(audioUrls, audio.InitializationRange, audio.IndexRange, ct)
            : Task.FromResult<(byte[] InitBytes, SidxTable Sidx)?>(null);

        await Task.WhenAll(vTask, aTask).ConfigureAwait(false);
        var vRes = vTask.Result;
        var aRes = aTask.Result;

        string mpdXml;
        if (vRes is not null)
        {
            var vTrack = new TrackState(videoUrls, videoMime, vRes.Value.InitBytes, vRes.Value.Sidx.Segments);
            TrackState? aTrack = aRes is not null
                ? new TrackState(audioUrls, audioMime, aRes.Value.InitBytes, aRes.Value.Sidx.Segments)
                : null;

            mpdXml = DashManifestBuilder.BuildSegmentTemplateMpd(
                video,
                vRes.Value.Sidx,
                videoInitUrl: $"{baseOrigin}/v/init.mp4",
                videoMediaTemplateUrl: $"{baseOrigin}/v/seg_$Number$.m4s",
                audio: aTrack is not null ? audio : null,
                audioSidx: aRes?.Sidx,
                audioInitUrl: aTrack is not null ? $"{baseOrigin}/a/init.mp4" : null,
                audioMediaTemplateUrl: aTrack is not null ? $"{baseOrigin}/a/seg_$Number$.m4s" : null,
                durationMs: durationMs);

            _session = new DashSession(
                id,
                Encoding.UTF8.GetBytes(mpdXml),
                vTrack,
                aTrack,
                videoUrls,
                audioUrls,
                videoMime,
                audioMime);

            AppLog.Info("LocalDashProxy",
                $"Session {id} registered (SegmentTemplate): qn={video.Qn} codecs={video.Codecs} vSegs={vTrack.Segments.Count} aSegs={aTrack?.Segments.Count ?? 0} audio={audio?.Id}({audio?.Codecs})");
        }
        else
        {
            string videoProxyUrl = $"{baseOrigin}/video.m4s";
            string? audioProxyUrl = audio is not null ? $"{baseOrigin}/audio.m4s" : null;
            mpdXml = DashManifestBuilder.BuildMpd(video, audio, durationMs, videoProxyUrl, audioProxyUrl);
            _session = new DashSession(id, Encoding.UTF8.GetBytes(mpdXml), null, null, videoUrls, audioUrls, videoMime, audioMime);
            AppLog.Warn("LocalDashProxy", $"Session {id} fell back to SegmentBase (sidx parse unavailable)");
        }

        return new Uri($"{baseOrigin}/manifest.mpd");
    }

    private async Task<(byte[] InitBytes, SidxTable Sidx)?> FetchInitAndSidxAsync(
        IReadOnlyList<string> urls,
        string? initRange,
        string? indexRange,
        CancellationToken ct)
    {
        if (urls.Count == 0) return null;
        if (!SidxParser.TryParseByteRange(initRange, out long initStart, out long initEnd)) return null;
        if (!SidxParser.TryParseByteRange(indexRange, out long idxStart, out long idxEnd)) return null;

        long fetchStart = Math.Min(initStart, idxStart);
        long fetchEnd = Math.Max(initEnd, idxEnd);
        if (fetchEnd - fetchStart > 512 * 1024) return null;

        byte[]? headerBytes = await FetchRangeBytesAsync(urls, fetchStart, fetchEnd, ct).ConfigureAwait(false);
        if (headerBytes is null || headerBytes.Length < (idxEnd - fetchStart + 1)) return null;

        int initOff = (int)(initStart - fetchStart);
        int initLen = (int)(initEnd - initStart + 1);
        int idxOff = (int)(idxStart - fetchStart);
        int idxLen = (int)(idxEnd - idxStart + 1);
        if (initOff < 0 || initOff + initLen > headerBytes.Length || idxOff < 0 || idxOff + idxLen > headerBytes.Length)
            return null;

        var sidx = SidxParser.Parse(headerBytes.AsSpan(idxOff, idxLen), idxEnd);
        if (sidx is null) return null;

        byte[] initBytes = new byte[initLen];
        Buffer.BlockCopy(headerBytes, initOff, initBytes, 0, initLen);
        return (initBytes, sidx);
    }

    private async Task<byte[]?> FetchRangeBytesAsync(IReadOnlyList<string> urls, long start, long end, CancellationToken ct)
    {
        for (int i = 0; i < urls.Count; i++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, urls[i]);
                req.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
                req.Headers.TryAddWithoutValidation("User-Agent", BiliClient.DefaultUserAgent);
                req.Headers.TryAddWithoutValidation("Range", $"bytes={start}-{end}");

                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                    return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                AppLog.Warn("LocalDashProxy", $"FetchRangeBytes upstream #{i} HTTP {(int)resp.StatusCode}");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppLog.Warn("LocalDashProxy", $"FetchRangeBytes upstream #{i} failed: {ex.Message}");
            }
        }
        return null;
    }

    public void ClearSession()
    {
        _session = null;
    }

    private static (HttpListener Listener, int Port) StartListenerOnFreePort()
    {
        Exception? lastErr = null;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int port = AllocateEphemeralPort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                return (listener, port);
            }
            catch (Exception ex)
            {
                lastErr = ex;
                try { listener.Close(); } catch { }
            }
        }
        throw new InvalidOperationException("Failed to start LocalDashProxy HttpListener.", lastErr);
    }

    private static int AllocateEphemeralPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                if (!_cts.IsCancellationRequested)
                    AppLog.Warn("LocalDashProxy", $"GetContextAsync error: {ex.Message}");
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx));
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            string path = ctx.Request.Url?.AbsolutePath ?? string.Empty;
            string method = ctx.Request.HttpMethod?.ToUpperInvariant() ?? "GET";
            bool isHead = method == "HEAD";

            var session = _session;
            if (session is null || !path.StartsWith($"/{session.Id}/", StringComparison.Ordinal))
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                return;
            }

            string tail = path[(session.Id.Length + 2)..];
            if (string.Equals(tail, "manifest.mpd", StringComparison.OrdinalIgnoreCase))
            {
                await WriteBytesResponseAsync(ctx, session.MpdBytes, "application/dash+xml", isHead).ConfigureAwait(false);
                return;
            }

            if (tail.StartsWith("v/", StringComparison.OrdinalIgnoreCase) && session.VideoTrack is not null)
            {
                await ServeSegmentTrackAsync(ctx, session.VideoTrack, tail[2..], isHead).ConfigureAwait(false);
                return;
            }

            if (tail.StartsWith("a/", StringComparison.OrdinalIgnoreCase) && session.AudioTrack is not null)
            {
                await ServeSegmentTrackAsync(ctx, session.AudioTrack, tail[2..], isHead).ConfigureAwait(false);
                return;
            }

            if (string.Equals(tail, "video.m4s", StringComparison.OrdinalIgnoreCase))
            {
                await ProxyRangeStreamAsync(ctx, session.FallbackVideoUrls, session.FallbackVideoMime, ctx.Request.Headers["Range"], isHead, force200: false).ConfigureAwait(false);
                return;
            }

            if (string.Equals(tail, "audio.m4s", StringComparison.OrdinalIgnoreCase))
            {
                await ProxyRangeStreamAsync(ctx, session.FallbackAudioUrls, session.FallbackAudioMime, ctx.Request.Headers["Range"], isHead, force200: false).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch (OperationCanceledException) { SafeAbort(ctx); }
        catch (HttpListenerException) { SafeAbort(ctx); }
        catch (IOException) { SafeAbort(ctx); }
        catch (Exception ex)
        {
            AppLog.Warn("LocalDashProxy", $"HandleRequest error: {ex.Message}");
            SafeAbort(ctx);
        }
    }

    private async Task ServeSegmentTrackAsync(HttpListenerContext ctx, TrackState track, string itemName, bool isHead)
    {
        if (string.Equals(itemName, "init.mp4", StringComparison.OrdinalIgnoreCase))
        {
            await WriteBytesResponseAsync(ctx, track.InitBytes, track.MimeType, isHead).ConfigureAwait(false);
            return;
        }

        if (itemName.StartsWith("seg_", StringComparison.OrdinalIgnoreCase) &&
            itemName.EndsWith(".m4s", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(itemName.AsSpan(4, itemName.Length - 8), out int segNum) &&
            segNum >= 1 && segNum <= track.Segments.Count)
        {
            var seg = track.Segments[segNum - 1];
            string upstreamRange = $"bytes={seg.StartByte}-{seg.EndByte}";
            await ProxyRangeStreamAsync(ctx, track.Urls, track.MimeType, upstreamRange, isHead, force200: true).ConfigureAwait(false);
            return;
        }

        ctx.Response.StatusCode = 404;
        ctx.Response.Close();
    }

    private async Task WriteBytesResponseAsync(HttpListenerContext ctx, byte[] data, string contentType, bool isHead)
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = contentType;
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.ContentLength64 = data.Length;
        if (!isHead)
        {
            await ctx.Response.OutputStream.WriteAsync(data, _cts.Token).ConfigureAwait(false);
        }
        ctx.Response.OutputStream.Close();
    }

    private async Task ProxyRangeStreamAsync(
        HttpListenerContext ctx,
        IReadOnlyList<string> urls,
        string fallbackMime,
        string? rangeHeader,
        bool isHead,
        bool force200)
    {
        if (urls.Count == 0)
        {
            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
            return;
        }

        HttpResponseMessage? upstreamResp = null;
        for (int i = 0; i < urls.Count; i++)
        {
            try
            {
                using var req = new HttpRequestMessage(isHead ? HttpMethod.Head : HttpMethod.Get, urls[i]);
                req.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
                req.Headers.TryAddWithoutValidation("User-Agent", BiliClient.DefaultUserAgent);
                if (!string.IsNullOrWhiteSpace(rangeHeader))
                    req.Headers.TryAddWithoutValidation("Range", rangeHeader);

                var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, _cts.Token).ConfigureAwait(false);
                if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300)
                {
                    upstreamResp = resp;
                    break;
                }

                AppLog.Warn("LocalDashProxy", $"Upstream #{i} returned {(int)resp.StatusCode} for range={rangeHeader ?? "full"}");
                resp.Dispose();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppLog.Warn("LocalDashProxy", $"Upstream #{i} failed: {ex.Message}");
            }
        }

        if (upstreamResp is null)
        {
            ctx.Response.StatusCode = 502;
            ctx.Response.Close();
            return;
        }

        using (upstreamResp)
        {
            ctx.Response.StatusCode = force200 ? 200 : (int)upstreamResp.StatusCode;
            ctx.Response.ContentType = fallbackMime;
            ctx.Response.Headers["Cache-Control"] = "no-store";

            if (!force200)
            {
                ctx.Response.Headers["Accept-Ranges"] = "bytes";
                if (upstreamResp.Content.Headers.ContentRange is { } cr)
                    ctx.Response.Headers["Content-Range"] = cr.ToString();
            }

            if (upstreamResp.Content.Headers.ContentLength is { } len && len >= 0)
                ctx.Response.ContentLength64 = len;

            if (!isHead)
            {
                await using var src = await upstreamResp.Content.ReadAsStreamAsync(_cts.Token).ConfigureAwait(false);
                byte[] buffer = new byte[64 * 1024];
                int read;
                while ((read = await src.ReadAsync(buffer, _cts.Token).ConfigureAwait(false)) > 0)
                {
                    await ctx.Response.OutputStream.WriteAsync(buffer.AsMemory(0, read), _cts.Token).ConfigureAwait(false);
                }
            }

            ctx.Response.OutputStream.Close();
        }
    }

    private static string CleanMime(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        int semi = raw.IndexOf(';');
        string clean = semi >= 0 ? raw[..semi].Trim() : raw.Trim();
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    private static void SafeAbort(HttpListenerContext ctx)
    {
        try { ctx.Response.Abort(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session = null;
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        try { _http.Dispose(); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
