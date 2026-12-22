using System.Diagnostics;
using BiliVision.Core.Playback;
using BiliVision.Interop;

namespace BiliVision.Player;

// Separate consumer so playback never depends on ETW permissions or event delivery.
internal sealed class MfSignalMonitor(MfTraceLog log)
{
    private readonly SignalSnapshot _snapshot = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Process? _process;
    private Task _reader = Task.CompletedTask;
    private volatile bool _stopping;
    private volatile string _display = "显示信息待采样";
    private long _lastCheck;
    private int _queryRunning;
    // Presentation can be submitted several frames ahead of the paused clock.
    private readonly Queue<long> _submitted = new();
    internal void ResetSubmitted() { lock (_submitted) _submitted.Clear(); }
    internal long SubmittedAt(long clock)
    {
        lock (_submitted)
            return _submitted.Where(x => x <= clock + 1000).DefaultIfEmpty(-1).Max();
    }
    internal string Summary => _display + "\n" + _snapshot.Render();

    internal async Task<bool> StartAsync()
    {
        try
        {
            RefreshDisplay(true);
            var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MfSignalProbe.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true
            };
            info.ArgumentList.Add(Environment.ProcessId.ToString());
            var child = Process.Start(info) ?? throw new InvalidOperationException();
            _process = child;
            _reader = Task.Run(() => ReadAsync(child));
            return await _ready.Task.WaitAsync(TimeSpan.FromMilliseconds(1800)).ConfigureAwait(false);
        }
        catch (TimeoutException) { log.Write("ETW startup pending, continue playback"); }
        catch (Exception ex) { Error($"startHR=0x{ex.HResult:X8}"); }
        return false;
    }

    private void Error(string reason)
    {
        _snapshot.Accept("ERROR " + reason);
        log.Write("ETW ERROR " + reason);
    }

    private async Task ReadAsync(Process child)
    {
        bool error = false;
        try
        {
            while (await child.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("ME291 "))
                {
                    var parts = line.Split(' ');
                    if (parts.Length >= 4 && parts[2].StartsWith("pts=") && long.TryParse(parts[2].AsSpan(4),out var time))
                    {
                        lock (_submitted)
                        {
                            if (_submitted.Count>0 && time<_submitted.Last()) _submitted.Clear();
                            _submitted.Enqueue(time);
                            if (_submitted.Count>90) _submitted.Dequeue();
                        }
                    }
                    if (parts.Length >= 4 && parts[3].StartsWith("total=") && uint.TryParse(parts[3].AsSpan(6),out var k) && k % 60 != 1)
                    {
                        _snapshot.Accept(line);
                        continue;
                    }
                }
                log.Write("ETW " + line);
                _snapshot.Accept(line);
                if (line.StartsWith("READY ")) _ready.TrySetResult(true);
                if (line.StartsWith("ERROR ")) { error = true; _ready.TrySetResult(false); }
            }
            if (!_stopping && !error) Error("unexpected_exit");
        }
        catch (Exception ex) { Error($"readHR=0x{ex.HResult:X8}"); }
        finally
        {
            _ready.TrySetResult(false);
            try { child.StandardInput.Close(); } catch { }
        }
    }

    internal static string Describe(DisplayInfo? d) => d == null ? "显示信息未知" :
        $"DXGI {d.PhysicalWidth}×{d.PhysicalHeight} {d.BitsPerColor}bpc {SignalSnapshot.Color(d.ColorSpace.ToString())} ({d.ColorSpace}) " +
        $"峰值/全屏/黑位/SDR白 {d.MaxLuminance:0.##}/{d.MaxFullFrameLuminance:0.##}/{d.MinLuminance:0.####}/{d.SdrWhiteNits:0.##} nit";

    internal void RefreshDisplay(bool force = false)
    {
        long now = Environment.TickCount64;
        if (_stopping || (!force && now - _lastCheck < 5000) || Interlocked.Exchange(ref _queryRunning, 1) != 0) return;
        _lastCheck = now;
        nint hwnd = App.MainWin?.Hwnd ?? 0;
        _ = Task.Run(() =>
        {
            try
            {
                var d = DisplayInfo.Query(hwnd);
                var text = Describe(d);
                if (!_stopping && (force || _display != text))
                {
                    _display = text;
                    log.Write($"display sample {d?.BestLabel} {text}");
                }
            }
            catch (Exception e) { log.Write($"display query hr=0x{e.HResult:X8}"); }
            finally { Volatile.Write(ref _queryRunning, 0); }
        });
    }

    internal async Task StopAsync()
    {
        if (_stopping) return;
        _stopping = true;
        try { _process?.StandardInput.Close(); } catch { }
        try { await _reader.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception e) { log.Write($"ETW drain hr=0x{e.HResult:X8}"); }
        finally
        {
            _process?.Dispose();
            log.Write("final sample " + Summary.Replace("\n", " | "));
            log.Dispose();
        }
    }
}
