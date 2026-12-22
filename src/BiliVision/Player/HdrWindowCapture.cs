using BiliVision.Core.Playback;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BiliVision.Player;

internal static class HdrWindowCapture
{
    public static Task<HdrReading> GrabAsync(nint hwnd, bool test = false) => Task.Run(() =>
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"HdrWindowProbe.exe"))
        {
            UseShellExecute=false, CreateNoWindow=true, WindowStyle=ProcessWindowStyle.Hidden,
            RedirectStandardOutput=true, RedirectStandardError=true
        };
        if (test) info.ArgumentList.Add("--self-test");
        else
        {
            info.ArgumentList.Add(hwnd.ToString());
            info.ArgumentList.Add(Environment.ProcessId.ToString());
        }
        using var child=Process.Start(info) ?? throw new IOException("采集器未能启动");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var registration=timeout.Token.Register(() => {try {child.Kill();} catch {}});
        try
        {
            var input=child.StandardOutput.BaseStream;
            Span<int> header=stackalloc int[4];
            input.ReadExactly(MemoryMarshal.AsBytes(header));
            int w=header[1], h=header[2];
            if (header[0]!=0x31475248 || header[3]!=10 || w<96 || h<54 || (long)w*h>36000000)
                throw new IOException("采集器未返回有效的 FP16 帧");
            var buffer=GC.AllocateUninitializedArray<ushort>(w*h*4);
            input.ReadExactly(MemoryMarshal.AsBytes(buffer.AsSpan()));
            child.WaitForExit();
            if(child.ExitCode!=0) throw new IOException("窗口采集被中断");
            return new HdrReading(w,h,buffer);
        }
        catch(EndOfStreamException)
        {
            child.WaitForExit();
            if(timeout.IsCancellationRequested) throw new TimeoutException("采集超时");
            string error=child.StandardError.ReadToEnd().Trim();
            throw new IOException($"窗口采集失败 ({child.ExitCode}) {error}");
        }
        finally { try { if (!child.HasExited) child.Kill(); } catch {} }
    });
}
