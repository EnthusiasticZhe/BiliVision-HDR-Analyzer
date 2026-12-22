using BiliVision.Core.Playback;
using Xunit;

namespace BiliVision.Core.Tests;

public class SignalTests
{
    [Fact]
    public void NoStatisticsOrUnavailableEventsDoNotClaimOverlay()
    {
        var s = new SignalSnapshot();
        Assert.Contains("未观测", s.Render());
        s.Accept("ERROR start=5");
        s.Accept("ME165 hr=2147500037 mode=1");
        s.Accept("ME325 found=1 kind=1");
        Assert.Contains("权限不足", s.Render());
        Assert.Contains("扫描输出", s.Render());
        Assert.DoesNotContain("Overlay", s.Render());
        Assert.DoesNotContain("MPO 调用 成功", s.Render());
    }
    [Fact]
    public void ContainerAndWindowsUseDifferentTransferEnums()
    {
        Assert.Equal("unknown", MfFragment.DescribeColor("nclx"u8));
        Assert.Contains("transfer=18HLG matrix=9 full=1", MfFragment.DescribeColor([110,99,108,120,0,9,0,18,0,9,128]));
        Assert.Contains("transfer=16PQ matrix=9 full=?", MfFragment.DescribeColor([110,99,108,99,0,9,0,16,0,9]));
    }

    [Fact]
    public void IndependentRequestsAndOutputs()
    {
        var s = new SignalSnapshot();
        s.Accept("READY VP=0 ME=0 D11=0 DXGI=5");
        s.Accept("D111722 fmt=104 w=3840 h=2160");
        s.Accept("VP103 in=104 out=24 src=18 dst=12 lin=1000 lout=1800");
        s.Accept("ME250 fmt=10 cs=1 w=1920 h=1080");
        s.Accept("ME393 edr=1 content=1000 display=1800 policy=0 lower=1");
        var r = s.Render();
        Assert.Contains("3/4", r);
        Assert.Contains("P010 3840×2160", r);
        Assert.Contains("HLG/2020 → RGB10A2 RGB PQ/2020", r);
        Assert.Contains("RGBA16F RGB 线性/709", r);
        Assert.Contains("策略/降亮 0/1", r);
    }
    [Fact]
    public void RejectUnknownFieldsAndKeepStatsSeparate()
    {
        var s = new SignalSnapshot();
        s.Accept("VP119 in=? out=1 src=invalid dst=600");
        s.Accept("ME165 hr=0 mode=1");
        s.Accept("ME325 found=0 kind=1");
        s.Accept("DXGI56 hr=0");
        Assert.Contains("cs#600", s.Render());
        Assert.Contains("Overlay", s.Render());
        Assert.DoesNotContain("扫描输出", s.Render());
        s.Accept("ME165 hr=? mode=1");
        s.Accept("DXGI56 hr=1");
        Assert.DoesNotContain("Overlay", s.Render());
        Assert.DoesNotContain("MPO 调用 成功", s.Render());
        Assert.Equal("RGB G22/2020", SignalSnapshot.Color("17"));
    }
}
