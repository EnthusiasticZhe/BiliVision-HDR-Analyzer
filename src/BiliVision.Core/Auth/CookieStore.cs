using System.Text.Json;
using BiliVision.Core.Models;

namespace BiliVision.Core.Auth;

public sealed class SessionSnapshot
{
    public Dictionary<string, string> Cookies { get; set; } = new(StringComparer.Ordinal);
    public string? WbiImgKey { get; set; }
    public string? WbiSubKey { get; set; }
    public long WbiFetchedAtEpochSec { get; set; }
    public long BiliTicketFetchedAtEpochSec { get; set; }
}

/// <summary>
/// Thread-safe persistent store for Bilibili cookies, fingerprint tokens, and cached WBI keys.
/// </summary>
public sealed class CookieStore
{
    private readonly Lock _lock = new();
    private readonly string _filePath;
    private SessionSnapshot _snapshot = new();

    public CookieStore(string? filePath = null)
    {
        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BiliVision.HDRAnalyzer");
        _filePath = filePath ?? Path.Combine(baseDir, "session.json");
        Load();
    }

    public bool HasLoginSession
    {
        get
        {
            lock (_lock)
            {
                return _snapshot.Cookies.TryGetValue("SESSDATA", out var v) && !string.IsNullOrWhiteSpace(v);
            }
        }
    }

    public string? Csrf
    {
        get
        {
            lock (_lock)
            {
                return _snapshot.Cookies.TryGetValue("bili_jct", out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
            }
        }
    }

    public long? Mid
    {
        get
        {
            lock (_lock)
            {
                if (_snapshot.Cookies.TryGetValue("DedeUserID", out var v) && long.TryParse(v, out long mid) && mid > 0)
                    return mid;
                return null;
            }
        }
    }

    public string? GetCookie(string name)
    {
        lock (_lock)
        {
            return _snapshot.Cookies.TryGetValue(name, out var v) ? v : null;
        }
    }

    public void SetCookie(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(value))
                _snapshot.Cookies.Remove(name);
            else
                _snapshot.Cookies[name] = value;
            SaveLocked();
        }
    }

    public void SetCookies(IEnumerable<KeyValuePair<string, string>> cookies)
    {
        lock (_lock)
        {
            foreach (var kv in cookies)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                if (string.IsNullOrWhiteSpace(kv.Value))
                    _snapshot.Cookies.Remove(kv.Key);
                else
                    _snapshot.Cookies[kv.Key] = kv.Value;
            }
            SaveLocked();
        }
    }

    public void ApplySetCookieHeaders(IEnumerable<string> setCookieHeaders)
    {
        var updates = new List<KeyValuePair<string, string>>();
        foreach (string header in setCookieHeaders)
        {
            if (string.IsNullOrWhiteSpace(header)) continue;
            int semi = header.IndexOf(';');
            string pair = semi >= 0 ? header[..semi] : header;
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string name = pair[..eq].Trim();
            string val = pair[(eq + 1)..].Trim();
            if (!string.IsNullOrEmpty(name))
            {
                updates.Add(new KeyValuePair<string, string>(name, val));
            }
        }
        if (updates.Count > 0)
        {
            SetCookies(updates);
        }
    }

    public string BuildCookieHeader()
    {
        lock (_lock)
        {
            if (_snapshot.Cookies.Count == 0) return string.Empty;
            return string.Join("; ", _snapshot.Cookies.Select(kv => $"{kv.Key}={kv.Value}"));
        }
    }

    public WbiKeys? GetCachedWbiKeys(long maxAgeSeconds = 12 * 3600)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(_snapshot.WbiImgKey) || string.IsNullOrWhiteSpace(_snapshot.WbiSubKey))
                return null;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (now - _snapshot.WbiFetchedAtEpochSec > maxAgeSeconds)
                return null;
            return new WbiKeys(_snapshot.WbiImgKey, _snapshot.WbiSubKey, _snapshot.WbiFetchedAtEpochSec);
        }
    }

    public void SaveWbiKeys(WbiKeys keys)
    {
        lock (_lock)
        {
            _snapshot.WbiImgKey = keys.ImgKey;
            _snapshot.WbiSubKey = keys.SubKey;
            _snapshot.WbiFetchedAtEpochSec = keys.FetchedAtEpochSec;
            SaveLocked();
        }
    }

    public long BiliTicketFetchedAtEpochSec
    {
        get { lock (_lock) return _snapshot.BiliTicketFetchedAtEpochSec; }
        set { lock (_lock) { _snapshot.BiliTicketFetchedAtEpochSec = value; SaveLocked(); } }
    }

    public void ClearLoginCookies()
    {
        lock (_lock)
        {
            _snapshot.Cookies.Remove("SESSDATA");
            _snapshot.Cookies.Remove("bili_jct");
            _snapshot.Cookies.Remove("DedeUserID");
            _snapshot.Cookies.Remove("DedeUserID__ckMd5");
            _snapshot.Cookies.Remove("sid");
            SaveLocked();
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_filePath)) return;
                string json = File.ReadAllText(_filePath);
                var loaded = JsonSerializer.Deserialize(json, BiliJsonContext.Default.SessionSnapshot);
                if (loaded is not null)
                {
                    loaded.Cookies ??= new(StringComparer.Ordinal);
                    _snapshot = loaded;
                }
            }
            catch
            {
                _snapshot = new();
            }
        }
    }

    private void SaveLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(_snapshot, BiliJsonContext.Default.SessionSnapshot);
            File.WriteAllText(_filePath, json);
        }
        catch
        {
            // Ignore transient IO failures during persistence.
        }
    }
}
