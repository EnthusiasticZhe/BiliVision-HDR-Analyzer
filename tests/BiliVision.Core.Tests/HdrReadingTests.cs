using BiliVision.Core.Playback;
using Xunit;

namespace BiliVision.Core.Tests;

public class HdrReadingTests
{
    private static ushort[] Make(Func<int,int,float> pixels, float alpha=1)
    {
        var data = new ushort[192*108*4];
        for(int y=0;y<108;y++) for(int x=0;x<192;x++)
        {
            int offset=(y*192+x)*4;
            data[offset]=data[offset+1]=data[offset+2]=BitConverter.HalfToUInt16Bits((Half)pixels(x,y));
            data[offset+3]=BitConverter.HalfToUInt16Bits((Half)alpha);
        }
        return data;
    }
    [Fact]
    public void ReferenceWhiteAndHighlights()
    {
        var image=new HdrReading(192,108,Make((x,_)=>x<96?1f:12.5f));
        Assert.Equal(540,image.Mean,6);
        Assert.Equal(1000,image.Peak,6);
        Assert.Equal(80,image.Percentile(.5),1);
        Assert.Equal(1000,image.Percentile(.99),1);
        Assert.Equal(192*108,image.Counts.Sum());
    }
    [Fact]
    public void NegativeWideGamutComponent()
    {
        var rgb=Make((x,y)=>1f);
        for(int i=0;i<rgb.Length;i+=4) rgb[i]=BitConverter.HalfToUInt16Bits((Half)(-1f));
        Assert.Equal(80*(1-2*.2126),new HdrReading(192,108,rgb).Mean,5);
    }
    [Fact]
    public void RejectBadFrames()
    {
        Assert.Throws<InvalidDataException>(()=>new HdrReading(192,108,Make((x,y)=>0)));
        Assert.Throws<InvalidDataException>(()=>new HdrReading(192,108,Make((x,y)=>1,0)));
        Assert.Throws<InvalidDataException>(()=>new HdrReading(192,108,Make((x,y)=>float.NaN)));
        Assert.Throws<InvalidDataException>(()=>new HdrReading(192,108,new ushort[20]));
    }
    [Fact]
    public void MatchStructureAndComputeBands()
    {
        var r=new HdrReading(192,108,Make((x,y)=>x<64?.5f:2f));
        var s=new HdrReading(192,108,Make((x,y)=>x<64?1f:4f));
        var other=new HdrReading(192,108,Make((x,y)=>y<54?.5f:2f));
        var match=r.Similarity(s);
        Assert.True(match.Image>.999 && match.Edges>.999);
        Assert.True(r.Similarity(other).Edges<.1);
        Assert.All(r.Bands(s),b=>Assert.Equal(2*b.Reference,b.Other,5));
        Assert.Contains("-50.0%",HdrReport.Render(r,s,new(100000,333333),.01,true,match,true,99));
        Assert.Contains("同帧未确认",HdrReport.Render(r,s,new(100000,333333),.01,false,match,false,99));
    }
    [Fact]
    public void ReorderedFramesAndClockFallback()
    {
        var t=new FrameTimeline();
        Assert.Throws<InvalidOperationException>(()=>t.Resolve(10000,-1));
        t.Add(0,333667,true);
        t.Add(667334,400000,false);
        t.Add(333667,333667,false);
        var (stamp,confirmed)=t.Resolve(400000,333670);
        Assert.True(confirmed);
        Assert.Equal(333667,stamp.Ticks);
        Assert.True(stamp.Matches(.033367));
        Assert.False(stamp.Matches(.0667334));
        Assert.False(t.Resolve(400000,-1).Presented);
        Assert.False(t.Resolve(400000,30000000).Presented);
        t.Add(90000000,333667,true);
        Assert.Throws<InvalidOperationException>(()=>t.Resolve(400000,333667));
    }
}
