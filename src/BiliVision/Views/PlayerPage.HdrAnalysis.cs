using System.Globalization;
using BiliVision.Core.Playback;
using BiliVision.Core.Settings;
using BiliVision.Interop;
using BiliVision.Player;
using Microsoft.UI.Xaml;

namespace BiliVision.Views;

public sealed partial class PlayerPage
{
    private sealed record Anchor(string Stream, SampleTime Time, bool Etw, HdrReading Reading,
        DisplayInfo Display, string Log);
    private Anchor? _anchor;
    private bool _capturingFrame;
    internal bool CapturingHdr => _capturingFrame;
    private string _analysisText = "全屏同帧分析 · MF 按 F6 取样，切到桌面杜比后按 F7 对比";
    private string StreamKey => $"{_currentCid}/{_activeVideo?.Qn}/{_activeVideo?.Codecs}/{_activeVideo?.Width}x{_activeVideo?.Height}/{_activeVideo?.Bandwidth}";

    private static void WriteMeasurement(string file,string text)
    {
        Directory.CreateDirectory(MfTraceLog.Folder);
        File.AppendAllText(file,$"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}{Environment.NewLine}");
    }
    private async Task AnalyzeFrameAsync(bool reference)
    {
        if (_capturingFrame || _windowClosingCleanupDone) return;
        var mf=_mfPlayer;
        var engine=VideoSurface.Engine;
        var key=StreamKey;
        var anchor=_anchor;
        var hwnd=App.MainWin?.Hwnd ?? 0;
        string file=Path.Combine(MfTraceLog.Folder,$"HDR-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log");
        string message="";
        bool hide=false;
        double previousOpacity=DanmakuLayer.Opacity;
        bool previousHud=_hudVisible;
        void CheckWindow()
        {
            if (_windowClosingCleanupDone || key!=StreamKey || reference!=_usingWindowsMf ||
                mf!=_mfPlayer || engine!=VideoSurface.Engine || App.MainWin?.IsFullscreen!=true ||
                App.MainWin.Hwnd!=hwnd || hwnd==0)
                throw new InvalidOperationException("请在同一视频的全屏播放页操作");
            if (_activeVideo is not {IsDolbyVision:true} || _currentCid<=0)
                throw new InvalidOperationException("请选择在线杜比视界画质");
            if (_activeSubtitle!=null) throw new InvalidOperationException("请先关闭字幕，再采样");
            if (_commentsDrawerOpen || _flyoutOpen || PlayerErrorBar.IsOpen) throw new InvalidOperationException("请关闭浮层后重试");
        }
        try
        {
            _capturingFrame=true;
            if (reference && !_usingWindowsMf) throw new InvalidOperationException("先切换到原生 MF 杜比，再按 F6");
            if (!reference && (_usingWindowsMf || engine==null || _hdrStatus?.EffectiveMode!=HdrOutputMode.DolbyVisionTvLed))
                throw new InvalidOperationException("请先切到桌面杜比 scRGB 16F，播放稳定后按 F7");
            CheckWindow();
            if(!reference && (anchor==null || anchor.Stream!=key))
                throw new InvalidOperationException("缺少本视频的 MF 参考帧，请在此播放页先按 F6");
            if(reference && (mf==null || !mf.IsActive || mf.Local))
                throw new InvalidOperationException("等待在线 MF 播放稳定后重试");
            if (!reference) file=anchor!.Log;
            else _anchor=null;
            hide=true;
            if (_hudVisible) ToggleHud();
            HideOsc();
            App.MainWin?.SetPlayerOverlayHintVisible(false);
            DanmakuLayer.Opacity=0;
            ActionOsdPill.Visibility=Visibility.Collapsed;
            if (reference)
            {
                mf!.Pause();
                // Give the media clock and ETW real-time buffers time to drain after pause.
                await Task.Delay(1600);
            }
            else
            {
                var target=anchor!.Time;
                WriteMeasurement(file,$"mpv exact request pts={target.Ticks} duration={target.Duration}");
                await engine!.SeekAnalysisFrameAsync(target.Seconds);
                await Task.Delay(650);
                CheckWindow();
                double actual=engine.AnalysisPosition();
                // A container timescale rounded just above the previous PTS can land a frame late.
                if (!target.Matches(actual) && actual>target.Seconds && actual-target.Seconds<target.Period*1.6)
                {
                    WriteMeasurement(file,$"mpv overshoot={actual:F7} retry quarter-frame earlier");
                    await engine.SeekAnalysisFrameAsync(target.Seconds-target.Period*.25);
                    await Task.Delay(650);
                }
            }
            CheckWindow();
            var t=reference ? mf!.PausePoint() : (Time:anchor!.Time, Presented:anchor.Etw);
            double pos=reference ? mf!.GetCurrentPositionSeconds() : engine!.AnalysisPosition();
            if (!reference && !t.Time.Matches(pos))
                throw new InvalidOperationException($"定位偏差 {(pos-t.Time.Seconds)*1000:F1} ms，请重试 F7");
            if (BufferingRing.IsActive) throw new InvalidOperationException("视频缓冲中，请稍后重试");
            if (OscLayer.Visibility==Visibility.Visible || DiagHud.Visibility==Visibility.Visible)
                throw new InvalidOperationException("界面尚未隐藏，请重试");
            var display=await Task.Run(()=>DisplayInfo.Query(hwnd));
            if (display is not { IsHdr: true }) throw new InvalidOperationException("未检测到 HDR 桌面，跳过亮度对比");
            if (!reference && anchor!.Display!=display)
                throw new InvalidOperationException("显示器或 HDR 参数改变，请重新采样");
            CheckWindow();
            string label=reference ? "MF" : "mpv";
            WriteMeasurement(file,$"{label} stream={key} clock={pos:F7} targetPTS={t.Time.Ticks} duration={t.Time.Duration} ETWmatch={t.Presented} {MfSignalMonitor.Describe(display)}");
            if (!reference)
                WriteMeasurement(file,$"mpv estimated-frame={engine!.GetPropertyString("estimated-frame-number")} smpte={engine.GetPropertyString("video-frame-info/estimated-smpte-timecode")} target={engine.GetPropertyString("target-trc")} peak={engine.GetPropertyString("target-peak")}");
            var reading=await HdrWindowCapture.GrabAsync(hwnd);
            CheckWindow();
            if (ActionOsdPill.Visibility==Visibility.Visible || OscLayer.Visibility==Visibility.Visible ||
                DiagHud.Visibility==Visibility.Visible || BufferingRing.IsActive ||
                (reference ? !mf!.IsFramePaused || mf.PausePoint().Time.Ticks!=t.Time.Ticks :
                  Math.Abs(engine!.AnalysisPosition()-pos)>0.0005))
                throw new InvalidOperationException("画面或界面发生变化，已丢弃本次采样");
            if (Math.Abs((double)reading.Width/display.PhysicalWidth-1)>.015 ||
                Math.Abs((double)reading.Height/display.PhysicalHeight-1)>.015)
                throw new InvalidOperationException("采集尺寸与全屏显示不符，请重新全屏");
            WriteMeasurement(file,$"{label} scRGB16F {reading.Summary}");
            MarkComparison();
            if (reference)
            {
                _anchor=new(key,t.Time,t.Presented,reading,display,file);
                WriteMeasurement(file,$"MF trace={mf!.LogFile}");
                _analysisText=$"MF {t.Time.Seconds:F4}s · 平均 {reading.Mean:F2} nit · {(t.Presented?"提交时间匹配":"时间估算")} · F7 对照";
                message=$"MF 已采样 {t.Time.Seconds:F3}s · 切到桌面杜比后按 F7";
            }
            else
            {
                var first=anchor!.Reading;
                var match=first.Similarity(reading);
                bool aligned=t.Presented && match.Image>=.98 && match.Edges>=.94;
                string status=aligned ? "时间与结构吻合" : "同帧未确认";
                WriteMeasurement(file,$"{status} dtMs={(pos-t.Time.Seconds)*1000:F4} structure={match.Image:F5} edges={match.Edges:F5}");
                foreach(var band in first.Bands(reading))
                    WriteMeasurement(file,$"MF range=[{band.Low},{band.High}) n={band.N} MF={band.Reference:F3} mpv={band.Other:F3}");
                var report=Path.ChangeExtension(file,".html");
                File.WriteAllText(report,HdrReport.Render(first,reading,t.Time,pos,t.Presented,match,aligned,_currentCid));
                double delta=100*(first.Mean/reading.Mean-1);
                _analysisText=$"{status} · MF {first.Mean:F2} / mpv {reading.Mean:F2} nit · 结构 {match.Image:F3} 边缘 {match.Edges:F3}";
                message=aligned ? $"MF 平均亮度相对 mpv {delta:+0.0;-0.0;0}% · 报告已保存" : "同帧未确认 · 请查看报告或换有细节的场景";
            }
        }
        catch(Exception ex)
        {
            message=ex is TimeoutException ? "等待定位或采集超时，请重试" : ex.Message;
            _analysisText="采样未完成 · "+message;
            try { WriteMeasurement(file,$"invalid {message} hr=0x{ex.HResult:X8}"); } catch {}
        }
        finally
        {
            _capturingFrame=false;
            if (!_windowClosingCleanupDone)
            {
                if (hide)
                {
                    DanmakuLayer.Opacity=previousOpacity;
                    if (previousHud && !_hudVisible) ToggleHud();
                }
                if (_hudVisible) RefreshHudText();
                ShowTransientToast(message);
            }
        }
    }
}
