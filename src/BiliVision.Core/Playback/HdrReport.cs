using System.Globalization;
using System.Text;

namespace BiliVision.Core.Playback;

public static class HdrReport
{
    public static string Render(HdrReading a, HdrReading b, SampleTime time, double pos, bool etw,
        (double Image, double Edges) score, bool ok, long cid)
    {
        static string N(double v) => v.ToString("0.00",CultureInfo.InvariantCulture);
        string Delta(double x,double y) => ok && y>0.001 ?
            (100*(x/y-1)).ToString("+0.0;-0.0;0",CultureInfo.InvariantCulture)+"%" : "—";
        var body=new StringBuilder();
        var bands=new StringBuilder();
        var graph=new StringBuilder();
        var x=a.Levels; var y=b.Levels;
        for(int i=0;i<x.Length;i++)
            body.Append($"<tr><th>{HdrReading.Names[i]}</th><td>{N(x[i])}</td><td>{N(y[i])}</td><td>{Delta(x[i],y[i])}</td></tr>");
        foreach(var v in a.Bands(b))
            bands.Append($"<tr><th>{v.Low:0.#} – {(v.High>10000?"以上":v.High.ToString("0"))}</th><td>{N(v.Reference)}</td><td>{N(v.Other)}</td><td>{Delta(v.Reference,v.Other)}</td><td>{v.N:N0}</td></tr>");
        for(int j=HdrReading.Bounds.Length-1;j>=0;j--)
        {
            double m=100d*a.Counts[j]/a.Pixels,p=100d*b.Counts[j]/b.Pixels;
            string range=j==a.Counts.Length-1?"≥ 1000":$"{HdrReading.Bounds[j]:0.#} – {HdrReading.Bounds[j+1]:0.#}";
            graph.Append($"<div class=row><span>{range}</span><div><i style='width:{N(m)}%'></i><i style='width:{N(p)}%'></i></div><b>{N(m)}%</b><b>{N(p)}%</b></div>");
        }
        return $$"""
<!DOCTYPE html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>HDR 亮度对照 · {{cid}}</title>
<style>
*{box-sizing:border-box}body{margin:0 auto;padding:4vw 3vw 64px;max-width:1120px;background:#10151d;color:#edf1f7;font:15px/1.65 "Segoe UI","Microsoft YaHei UI",sans-serif;font-variant-numeric:tabular-nums}
header{border-bottom:1px solid #3c485d;padding-bottom:22px}h1{font-size:clamp(24px,4vw,42px);margin:12px 0}h2{font-size:19px;margin:0 0 15px}p,small{color:#b2c0d1}strong{color:{{(ok?"#70e8cb":"#ffcc79")}}}
article{background:#192230;border:1px solid #2b394d;padding:22px;border-radius:16px;margin-top:20px;overflow:auto}.grid{display:grid;grid-template-columns:1fr 1fr;gap:18px}.grid article{min-width:0}table{width:100%;border-collapse:collapse}th{text-align:left;font-weight:500}td,th{padding:7px 4px;border-bottom:1px solid #2d3a4d;white-space:nowrap}td{text-align:right}
td:nth-child(2),b:nth-child(3),em{color:#70e8cb}td:nth-child(3),b:nth-child(4),u{color:#ff96b6}em,u{font-style:normal;text-decoration:none}
.row{display:grid;grid-template-columns:86px 1fr 62px 62px;align-items:center;gap:6px;height:34px;font-size:13px}b{text-align:right;font-weight:500}i{display:block;height:6px;background:#70e8cb;margin:2px 0;border-radius:3px}i+i{background:#ff96b6}
@media(max-width:860px){.grid{grid-template-columns:1fr;gap:0}article{padding:14px} }
</style>
<header><small>BiliVision　/　HDR Analyzer　·　CID {{cid}}　·　{{a.Width}} × {{a.Height}}　·　{{DateTime.Now:yyyy-MM-dd HH:mm:ss}}</small>
<h1>{{(ok?"MF 相对 mpv 的平均亮度 "+Delta(a.Mean,b.Mean):"同帧未确认，暂不计算差值")}}</h1>
<strong>{{(ok?"时间与画面结构吻合":"本组数据仅供排查，建议换有细节的场景重新采样")}}</strong>
<p>MF 样本 {{time.Seconds:F6}} s　·　mpv 暂停 {{pos:F6}} s　·　偏差 {{(pos-time.Seconds)*1000:F3}} ms　·　帧时长 {{time.Period*1000:F3}} ms<br>
MF 呈现提交时间{{(etw?"匹配":"未匹配，采用暂停时钟估算")}}　·　画面相关性 {{score.Image:F4}}　·　边缘相关性 {{score.Edges:F4}}</p>
<em>● 原生 MF　{{N(a.Mean)}} nit</em>　　 <u>● mpv scRGB　{{N(b.Mean)}} nit</u></header>
<div class=grid><article><h2>画面亮度 · nit</h2><table><tr><th>统计量</th><td>MF</td><td>mpv</td><td>相对差</td></tr>{{body}}</table>
<p>非黑区域按各自亮度 ≥ 0.1 nit 统计。P50 表示一半像素不高于该值。</p></article>
<article><h2>亮度分布 · 像素占比</h2><div class=row><span>区间 / nit</span><div></div><b>MF</b><b>mpv</b></div>{{graph}}
<small>每行按整幅画面计，区间含下界、不含上界。</small></article></div>
<article><h2>相同位置的亮度变化</h2><table><tr><th>MF 区间 / nit</th><td>MF 平均</td><td>mpv 平均</td><td>相对差</td><td>样本数</td></tr>{{bands}}</table>
<p>每 4 × 4 像素取一个点，按 MF 亮度分组后读取 mpv 相同坐标，忽略不足 32 个点的区间。相对差以 mpv 为基准，负数表示 MF 较暗。</p></article>
<p>Windows Graphics Capture · FP16 scRGB · 全屏窗口含片内黑边。亮度按线性 RGB 换算，反映采集到的画面信号，无法测出电视面板亮度、实际 HDMI 模式或杜比插件内部曲线。窗口采集可能改变呈现路径。时间和结构核对不能证明解码帧完全相同。</p>
</html>
""";
    }
}
