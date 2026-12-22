using System.Security.Cryptography;
using System.Text;

namespace BiliVision.Core.Auth;

public sealed record WbiKeys(string ImgKey, string SubKey, long FetchedAtEpochSec);

/// <summary>
/// Implements Bilibili WBI query parameter signing (mixinKey + wts + w_rid).
/// </summary>
public static class WbiSigner
{
    private static readonly int[] MixinKeyEncTab =
    [
        46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49,
        33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40,
        61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11,
        36, 20, 34, 44, 52
    ];

    public static string GenMixinKey(string rawKey)
    {
        var sb = new StringBuilder(32);
        foreach (int idx in MixinKeyEncTab)
        {
            if (idx < rawKey.Length)
            {
                sb.Append(rawKey[idx]);
                if (sb.Length == 32) break;
            }
        }
        return sb.ToString();
    }

    public static string ExtractKeyFromUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        int slash = url.LastIndexOf('/');
        string file = slash >= 0 ? url[(slash + 1)..] : url;
        int dot = file.IndexOf('.');
        return dot > 0 ? file[..dot] : file;
    }

    public static Dictionary<string, string> SignQuery(
        IDictionary<string, string> parameters,
        WbiKeys keys,
        long? nowEpochSec = null)
    {
        long wts = nowEpochSec ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string mixinKey = GenMixinKey(keys.ImgKey + keys.SubKey);

        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in parameters)
        {
            sorted[kv.Key] = FilterValue(kv.Value ?? string.Empty);
        }
        sorted["wts"] = wts.ToString();

        var queryBuilder = new StringBuilder();
        bool first = true;
        foreach (var kv in sorted)
        {
            if (!first) queryBuilder.Append('&');
            first = false;
            queryBuilder.Append(PercentEncodeUtf8(kv.Key));
            queryBuilder.Append('=');
            queryBuilder.Append(PercentEncodeUtf8(kv.Value));
        }

        string query = queryBuilder.ToString();
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(query + mixinKey));
        string wRid = Convert.ToHexStringLower(hash);

        var result = new Dictionary<string, string>(parameters.Count + 2, StringComparer.Ordinal);
        foreach (var kv in parameters)
        {
            result[kv.Key] = kv.Value;
        }
        result["wts"] = wts.ToString();
        result["w_rid"] = wRid;
        return result;
    }

    public static string BuildSignedQueryString(
        IDictionary<string, string> parameters,
        WbiKeys keys,
        long? nowEpochSec = null)
    {
        var signed = SignQuery(parameters, keys, nowEpochSec);
        var sb = new StringBuilder();
        bool first = true;
        foreach (var kv in signed)
        {
            if (!first) sb.Append('&');
            first = false;
            sb.Append(PercentEncodeUtf8(kv.Key));
            sb.Append('=');
            sb.Append(PercentEncodeUtf8(kv.Value));
        }
        return sb.ToString();
    }

    private static string FilterValue(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c is not ('!' or '\'' or '(' or ')' or '*'))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    public static string PercentEncodeUtf8(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        const string hex = "0123456789ABCDEF";
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        var sb = new StringBuilder(bytes.Length * 3);
        foreach (byte b in bytes)
        {
            bool unreserved =
                (b >= 'a' && b <= 'z') ||
                (b >= 'A' && b <= 'Z') ||
                (b >= '0' && b <= '9') ||
                b == '-' || b == '_' || b == '.' || b == '~';
            if (unreserved)
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%');
                sb.Append(hex[b >> 4]);
                sb.Append(hex[b & 0x0F]);
            }
        }
        return sb.ToString();
    }
}
