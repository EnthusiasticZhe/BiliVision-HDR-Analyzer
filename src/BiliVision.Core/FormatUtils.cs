namespace BiliVision.Core;

public static class FormatUtils
{
    public static string FormatCount(long count)
    {
        if (count >= 100_000_000) return $"{count / 100_000_000.0:F1}亿";
        if (count >= 10_000) return $"{count / 10_000.0:F1}万";
        return count.ToString();
    }

    public static string FormatDuration(long totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        var ts = TimeSpan.FromSeconds(totalSeconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    public static string FormatDurationMs(double totalSeconds) => FormatDuration((long)Math.Max(0, totalSeconds));

    public static string FormatPubDate(long pubDateSec)
    {
        if (pubDateSec <= 0) return string.Empty;
        return DateTimeOffset.FromUnixTimeSeconds(pubDateSec).ToLocalTime().ToString("yyyy-MM-dd");
    }

    public static string ToThumbnailUrl(string url, int width = 640, int height = 360)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Contains('@') || url.Contains('?'))
            return url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !uri.Host.EndsWith(".hdslb.com", StringComparison.OrdinalIgnoreCase))
            return url;

        string path = uri.AbsolutePath;
        if (path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
        {
            return $"{url}@{width}w_{height}h_1c.jpg";
        }
        return url;
    }
}
