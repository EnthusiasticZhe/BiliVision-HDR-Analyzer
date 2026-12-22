using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BiliVision.Interop;

namespace BiliVision.Player;

internal sealed class MfTraceLog : IDisposable
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliVision.HDRAnalyzer", "MF");
    private readonly object _sync = new();
    private readonly StreamWriter? _writer;
    private readonly System.Threading.Timer _watch;
    private long _heartbeat = Environment.TickCount64;
    private string _last = "initializing";
    private bool _done;
    public string FileName { get; } = $"MF-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..4]}.log";
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string name);
    public static bool PluginPresent => GetModuleHandleW("DolbyVisionPlugin.dll") != 0;
    public MfTraceLog()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            _writer = new StreamWriter(new FileStream(Path.Combine(Folder, FileName), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        }
        catch (Exception e) { AppLog.Warn("MF", "log unavailable " + e.Message); }
        Write($"HDR Analyzer pid={Environment.ProcessId} Windows={Environment.OSVersion.Version} pluginBefore={PluginPresent} mpvModule={GetModuleHandleW("libmpv-2.dll") != 0}");
        try
        {
            var display = DisplayInfo.Query(App.MainWin?.Hwnd ?? 0);
            Write($"display={display?.BestLabel} {display?.PhysicalWidth}x{display?.PhysicalHeight} hdr={display?.IsHdr} bpc={display?.BitsPerColor} peak={display?.MaxLuminance} white={display?.SdrWhiteNits}");
        }
        catch (Exception ex) { Write("display query " + ex.Message); }
        _watch = new System.Threading.Timer(_ =>
        {
            long age = Environment.TickCount64 - Interlocked.Read(ref _heartbeat);
            if (age > 4500) Write($"UI poll gap {age} ms; last={Volatile.Read(ref _last)}");
        }, null, 5000, 5000);
    }
    public void EndWatch() => _watch.Change(Timeout.Infinite, Timeout.Infinite);
    public void Poll(string value)
    {
        Volatile.Write(ref _last, value);
        Interlocked.Exchange(ref _heartbeat, Environment.TickCount64);
    }
    public void Write(string msg)
    {
        lock (_sync)
        {
            if (_done) return;
            try
            {
                string line = Regex.Replace(msg, @"https?://[^\s""']+", "[URL]", RegexOptions.IgnoreCase);
                _writer?.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} t{Environment.CurrentManagedThreadId} {line}");
                if (_writer == null) AppLog.Info("MF", line);
            }
            catch { }
        }
    }
    public void Dispose()
    {
        lock (_sync)
        {
            if (_done) return;
            Write("session disposed");
            _done = true; _watch.Dispose();
            try { _writer?.Dispose(); } catch { }
        }
    }
}
