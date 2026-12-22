using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BiliVision.Core.Auth;

namespace BiliVision.Core.Api;

public sealed class BiliApiException : Exception
{
    public int Code { get; }
    public BiliApiException(int code, string message)
        : base(string.IsNullOrWhiteSpace(message) ? $"Bilibili API error {code}" : $"[{code}] {message}")
    {
        Code = code;
    }
}

public sealed class BiliClient : IDisposable
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _fingerprintGate = new(1, 1);
    private readonly SemaphoreSlim _wbiGate = new(1, 1);

    public CookieStore Cookies { get; }

    public BiliClient(CookieStore cookies)
    {
        Cookies = cookies;
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    public async Task EnsureFingerprintCookiesAsync(CancellationToken ct = default)
    {
        string? buvid3 = Cookies.GetCookie("buvid3");
        string? buvid4 = Cookies.GetCookie("buvid4");
        string? ticket = Cookies.GetCookie("bili_ticket");
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool ticketFresh = !string.IsNullOrWhiteSpace(ticket) && (now - Cookies.BiliTicketFetchedAtEpochSec) < 2 * 86400;

        if (!string.IsNullOrWhiteSpace(buvid3) && !string.IsNullOrWhiteSpace(buvid4) && ticketFresh)
            return;

        await _fingerprintGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            buvid3 = Cookies.GetCookie("buvid3");
            buvid4 = Cookies.GetCookie("buvid4");
            if (string.IsNullOrWhiteSpace(buvid3) || string.IsNullOrWhiteSpace(buvid4))
            {
                try
                {
                    using var doc = await GetJsonRawAsync("https://api.bilibili.com/x/frontend/finger/spi", includeCookies: true, ct: ct).ConfigureAwait(false);
                    if (doc.RootElement.TryGetProperty("data", out var data))
                    {
                        string? b3 = data.GetStringOrNull("b_3");
                        string? b4 = data.GetStringOrNull("b_4");
                        var updates = new List<KeyValuePair<string, string>>();
                        if (!string.IsNullOrWhiteSpace(b3)) updates.Add(new("buvid3", b3));
                        if (!string.IsNullOrWhiteSpace(b4)) updates.Add(new("buvid4", b4));
                        if (updates.Count > 0) Cookies.SetCookies(updates);
                    }
                }
                catch
                {
                    // Best-effort fingerprint fetch.
                }
            }

            ticket = Cookies.GetCookie("bili_ticket");
            now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (string.IsNullOrWhiteSpace(ticket) || (now - Cookies.BiliTicketFetchedAtEpochSec) >= 2 * 86400)
            {
                await RefreshBiliTicketAsync(now, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _fingerprintGate.Release();
        }
    }

    private async Task RefreshBiliTicketAsync(long ts, CancellationToken ct)
    {
        try
        {
            byte[] keyBytes = Encoding.UTF8.GetBytes("XgwSnGZ1p");
            byte[] msgBytes = Encoding.UTF8.GetBytes($"ts{ts}");
            byte[] hmac = HMACSHA256.HashData(keyBytes, msgBytes);
            string hexSign = Convert.ToHexStringLower(hmac);

            var query = new Dictionary<string, string>
            {
                ["key_id"] = "ec02",
                ["hexsign"] = hexSign,
                ["context[ts]"] = ts.ToString(),
                ["csrf"] = Cookies.Csrf ?? string.Empty
            };

            string url = WithQuery("https://api.bilibili.com/bapis/bilibili.api.ticket.v1.Ticket/GenWebTicket", query);
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            AddDefaultHeaders(req, includeCookies: true, origin: "https://www.bilibili.com");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.GetInt32OrDefault("code", -1) == 0 &&
                doc.RootElement.TryGetProperty("data", out var data))
            {
                string? newTicket = data.GetStringOrNull("ticket");
                if (!string.IsNullOrWhiteSpace(newTicket))
                {
                    Cookies.SetCookie("bili_ticket", newTicket);
                    Cookies.BiliTicketFetchedAtEpochSec = ts;
                }
            }
        }
        catch
        {
            // Non-fatal if ticket endpoint is unreachable.
        }
    }

    public async Task<WbiKeys> EnsureWbiKeysAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh)
        {
            var cached = Cookies.GetCachedWbiKeys();
            if (cached is not null) return cached;
        }

        await _wbiGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh)
            {
                var cached = Cookies.GetCachedWbiKeys();
                if (cached is not null) return cached;
            }

            using var doc = await GetJsonRawAsync("https://api.bilibili.com/x/web-interface/nav", includeCookies: true, ct: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            if (!root.TryGetProperty("data", out var data) || !data.TryGetProperty("wbi_img", out var wbiImg))
            {
                throw new InvalidOperationException("Failed to retrieve WBI keys from nav endpoint.");
            }

            string imgKey = WbiSigner.ExtractKeyFromUrl(wbiImg.GetStringOrNull("img_url") ?? string.Empty);
            string subKey = WbiSigner.ExtractKeyFromUrl(wbiImg.GetStringOrNull("sub_url") ?? string.Empty);
            if (string.IsNullOrWhiteSpace(imgKey) || string.IsNullOrWhiteSpace(subKey))
            {
                throw new InvalidOperationException("Empty WBI keys returned by nav endpoint.");
            }

            var keys = new WbiKeys(imgKey, subKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Cookies.SaveWbiKeys(keys);
            return keys;
        }
        finally
        {
            _wbiGate.Release();
        }
    }

    public async Task<JsonDocument> GetJsonAsync(
        string url,
        bool includeCookies = true,
        string? origin = null,
        CancellationToken ct = default)
    {
        var doc = await GetJsonRawAsync(url, includeCookies, origin, ct).ConfigureAwait(false);
        EnsureApiCodeZero(doc.RootElement);
        return doc;
    }

    public async Task<JsonDocument> GetWbiJsonAsync(
        string path,
        IDictionary<string, string> parameters,
        bool includeCookies = true,
        string? origin = null,
        CancellationToken ct = default)
    {
        await EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        var keys = await EnsureWbiKeysAsync(forceRefresh: false, ct).ConfigureAwait(false);
        string url = BuildWbiUrl(path, parameters, keys);
        var doc = await GetJsonRawAsync(url, includeCookies, origin, ct).ConfigureAwait(false);
        int code = doc.RootElement.GetInt32OrDefault("code", 0);
        if (code == -403 || code == -412)
        {
            doc.Dispose();
            keys = await EnsureWbiKeysAsync(forceRefresh: true, ct).ConfigureAwait(false);
            url = BuildWbiUrl(path, parameters, keys);
            doc = await GetJsonRawAsync(url, includeCookies, origin, ct).ConfigureAwait(false);
        }
        EnsureApiCodeZero(doc.RootElement);
        return doc;
    }

    public async Task<JsonDocument> PostFormJsonAsync(
        string url,
        IDictionary<string, string> formFields,
        bool includeCookies = true,
        CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(formFields)
        };
        AddDefaultHeaders(req, includeCookies, origin: "https://www.bilibili.com");

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        CaptureResponseCookies(resp);
        resp.EnsureSuccessStatusCode();
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonDocument.Parse(body);
        EnsureApiCodeZero(doc.RootElement);
        return doc;
    }

    public async Task<byte[]> GetBytesAsync(string url, bool includeCookies = true, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AddDefaultHeaders(req, includeCookies);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    public async Task<byte[]> GetRangeBytesAsync(string url, long start, long end, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AddDefaultHeaders(req, includeCookies: false);
        req.Headers.TryAddWithoutValidation("Range", $"bytes={start}-{end}");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private async Task<JsonDocument> GetJsonRawAsync(
        string url,
        bool includeCookies,
        string? origin = null,
        CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AddDefaultHeaders(req, includeCookies, origin);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        CaptureResponseCookies(resp);
        resp.EnsureSuccessStatusCode();
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return JsonDocument.Parse(body);
    }

    private void AddDefaultHeaders(HttpRequestMessage req, bool includeCookies, string? origin = null)
    {
        req.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
        req.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
        if (!string.IsNullOrWhiteSpace(origin))
        {
            req.Headers.TryAddWithoutValidation("Origin", origin);
        }
        if (includeCookies)
        {
            string cookieHeader = Cookies.BuildCookieHeader();
            if (!string.IsNullOrWhiteSpace(cookieHeader))
            {
                req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            }
        }
    }

    private void CaptureResponseCookies(HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("Set-Cookie", out var values))
        {
            Cookies.ApplySetCookieHeaders(values);
        }
    }

    private static void EnsureApiCodeZero(JsonElement root)
    {
        int code = root.GetInt32OrDefault("code", 0);
        if (code != 0)
        {
            string msg = root.GetStringOrNull("message") ?? root.GetStringOrNull("msg") ?? string.Empty;
            throw new BiliApiException(code, msg);
        }
    }

    public static string BuildWbiUrl(string path, IDictionary<string, string> parameters, WbiKeys keys)
    {
        string qs = WbiSigner.BuildSignedQueryString(parameters, keys);
        return $"https://api.bilibili.com{path}?{qs}";
    }

    public static string WithQuery(string baseUrl, IDictionary<string, string> parameters)
    {
        if (parameters.Count == 0) return baseUrl;
        var sb = new StringBuilder(baseUrl);
        sb.Append(baseUrl.Contains('?') ? '&' : '?');
        bool first = true;
        foreach (var kv in parameters)
        {
            if (!first) sb.Append('&');
            first = false;
            sb.Append(WbiSigner.PercentEncodeUtf8(kv.Key));
            sb.Append('=');
            sb.Append(WbiSigner.PercentEncodeUtf8(kv.Value ?? string.Empty));
        }
        return sb.ToString();
    }

    public void Dispose() => _http.Dispose();
}

internal static class JsonElementExtensions
{
    public static string? GetStringOrNull(this JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
            return null;
        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString(),
            JsonValueKind.Number => val.GetRawText(),
            _ => null
        };
    }

    public static int GetInt32OrDefault(this JsonElement el, string prop, int fallback = 0)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
            return fallback;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num))
            return num;
        if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int parsed))
            return parsed;
        return fallback;
    }

    public static long GetInt64OrDefault(this JsonElement el, string prop, long fallback = 0)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
            return fallback;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out long num))
            return num;
        if (val.ValueKind == JsonValueKind.String && long.TryParse(val.GetString(), out long parsed))
            return parsed;
        return fallback;
    }

    public static bool GetBooleanOrDefault(this JsonElement el, string prop, bool fallback = false)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
            return fallback;
        return val.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => val.TryGetInt32(out int n) && n != 0,
            _ => fallback
        };
    }
}
