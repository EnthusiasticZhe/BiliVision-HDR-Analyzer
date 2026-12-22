using System.Collections.Concurrent;

namespace BiliVision;

public static class AppLog
{
    private static readonly BlockingCollection<string> Queue = new(boundedCapacity: 512);
    private static readonly string LogPath;

    static AppLog()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BiliVision.HDRAnalyzer");
        Directory.CreateDirectory(dir);
        LogPath = Path.Combine(dir, "app.log");

        try
        {
            var fi = new FileInfo(LogPath);
            if (fi.Exists && fi.Length > 2 * 1024 * 1024)
            {
                File.WriteAllText(LogPath, string.Empty);
            }
        }
        catch { }

        var writerThread = new Thread(DrainLoop)
        {
            IsBackground = true,
            Name = "BiliVision.AppLog"
        };
        writerThread.Start();
    }

    public static void Info(string tag, string message) => Write("INFO", tag, message);

    public static void Warn(string tag, string message) => Write("WARN", tag, message);

    public static void Error(string tag, string message, Exception? ex = null)
    {
        string text = ex is null ? message : $"{message} | {ex}";
        Write("ERR ", tag, text);
    }

    private static void Write(string level, string tag, string message)
    {
        try
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{tag}] {message}{Environment.NewLine}";
            Queue.TryAdd(System.Text.RegularExpressions.Regex.Replace(line, @"https?://[^\s""']+", "[URL]", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        }
        catch { }
    }

    public static void Flush(int timeoutMs = 200)
    {
        try
        {
            int waited = 0;
            while (Queue.Count > 0 && waited < timeoutMs)
            {
                Thread.Sleep(10);
                waited += 10;
            }
        }
        catch { }
    }

    private static void DrainLoop()
    {
        try
        {
            using var fs = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(fs) { AutoFlush = true };
            foreach (string line in Queue.GetConsumingEnumerable())
            {
                writer.Write(line);
            }
        }
        catch { }
    }
}
