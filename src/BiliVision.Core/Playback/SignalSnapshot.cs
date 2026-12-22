namespace BiliVision.Core.Playback;

// The latest sampled observation per event family. Do not infer HDMI mode or a Dolby curve.
public sealed class SignalSnapshot
{
    private readonly object _gate = new();
    private string _state = "准备采集";
    private string _decoder = "未知", _vp = "未观测", _swap = "未观测", _edr = "未观测";
    private string _present = "未知", _frame = "未知", _direct = "?", _overlay = "?";
    private string _input = "?", _output = "?";
    public static string Format(string value) => value switch
    {
        "103" => "NV12", "104" => "P010", "105" => "P016", "107" => "YUY2",
        "10" => "RGBA16F", "24" => "RGB10A2", "28" => "RGBA8", "87" => "BGRA8",
        "100" => "AYUV", "101" => "Y410", "102" => "Y416", "?" => "?", _ => "fmt#" + value
    };
    public static string Color(string value) => value switch
    {
        "0" or "2" => "RGB G22/709", "1" => "RGB 线性/709", "3" or "17" => "RGB G22/2020",
        "8" or "9" => "YUV G22/709", "10" or "11" or "15" => "YUV G22/2020",
        "12" or "14" => "RGB PQ/2020", "13" or "16" => "YUV PQ/2020",
        "18" or "19" => "YUV HLG/2020", "?" or "-1" => "?", _ => "cs#" + value
    };
    public void Accept(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;
        string Get(string key)
        {
            foreach (var part in parts)
                if (part.StartsWith(key + "=", StringComparison.Ordinal) && uint.TryParse(part.AsSpan(key.Length + 1), out _))
                    return part[(key.Length + 1)..];
            return "?";
        }
        var id = parts[0];
        lock (_gate)
        {
            switch (id)
            {
                case "READY":
                    var providers = new[] { "VP", "ME", "D11", "DXGI" };
                    int active = providers.Count(k => Get(k) == "0");
                    _state = $"已启用 {active}/4 个事件源" + (providers.Any(k => Get(k) == "5") ? " · 权限不足" : "");
                    break;
                case "ERROR":
                    _state = parts.Any(x => x.EndsWith("=5")) ? "权限不足 · 保留基础日志" : "采集失败 · 详见日志";
                    break;
                case "D111722":
                    _decoder = $"{Format(Get("fmt"))} {Get("w")}×{Get("h")}";
                    break;
                case "VP103": case "VP119": case "D111814":
                    string levels = id switch
                    {
                        "VP103" => $" max {Get("lin")}→{Get("lout")}",
                        "VP119" => $" light {Get("lin")}→{Get("lout")}", _ => ""
                    };
                    _vp = $"{id} {Format(Get("in"))} {Color(Get("src"))} → {Format(Get("out"))} {Color(Get("dst"))}{levels}";
                    break;
                case "VP121": _input = Get("max"); break;
                case "VP122": _output = Get("max"); break;
                case "ME159": case "ME250": case "ME290":
                    _swap = $"{id} {Format(Get("fmt"))} {Color(Get("cs"))} {Get("w")}×{Get("h")}";
                    break;
                case "ME268": case "ME393":
                    _edr = $"{Get("edr")} 内容/显示 {Get("content")}/{Get("display")} 策略/降亮 {Get("policy")}/{Get("lower")}";
                    break;
                case "ME165":
                    _present = Get("hr") != "0" ? "统计不可用" : Get("mode") switch
                    {
                        "0" => "合成", "1" => "Overlay", "2" => "无", "3" => "统计失败", _ => "未知"
                    };
                    break;
                case "ME325":
                    _frame = Get("found") != "1" ? "未知" : Get("kind") switch
                    {
                        "0" => "合成上屏", "1" => "扫描输出", "2" => "中间合成", _ => "未知"
                    };
                    break;
                case "ME291": _direct = Get("direct"); break;
                case "DXGI56": _overlay = Get("hr") switch { "0" => "成功", "?" => "?", _ => "未成功" }; break;
            }
        }
    }
    public string Render()
    {
        lock (_gate)
            return $"ETW · {_state}（本进程最近事件）\n" +
                   $"解码器请求 {_decoder} ｜ MF 交换链 {_swap}\n" +
                   $"视频处理 {_vp}\nHDR 元数据峰值 {_input}→{_output} ｜ EDR {_edr}\n" +
                   $"呈现统计 {_present} ｜ 帧 {_frame} ｜ Direct {_direct} ｜ MPO 调用 {_overlay}";
    }
}
