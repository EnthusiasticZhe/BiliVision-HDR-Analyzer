using System.Buffers.Binary;
using BiliVision.Core.Playback;
using Xunit;

namespace BiliVision.Core.Tests;

public class MfFragmentTests
{
    private static MfTrackInfo Track(int n=4) => new("hvc1",1,90000,3000,0,0,1920,1080,n,
        [0,0,0,1,64,1,42],new("dvvC",1,0,8,6,true,false,true,4),0,0,[],0);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void AnnexBPreservesRpuSeiAndSlice(int n)
    {
        byte[][] units=[[78,1,42],[38,1,50],[124,1,0,0,3,1,45]];
        var bytes=units.SelectMany(u=>new byte[n-1].Append((byte)u.Length).Concat(u)).ToArray();
        var t=Track(n);
        var converted=MfFragment.AnnexB(bytes,t,true,out int rpu);
        Assert.Equal(1,rpu);
        Assert.Equal(t.ParameterSets.Concat(units.SelectMany(x=>new byte[]{0,0,0,1}.Concat(x))).ToArray(),converted);
        Assert.Equal("dvhe.08",t.Renderer);
        Assert.Equal("dvhe.05",(t with {Dv=t.Dv! with {Profile=5}}).Renderer);
        Assert.Null((t with {Dv=t.Dv! with {RpuPresent=false}}).Renderer);
        Assert.Null((t with {Dv=t.Dv! with {ElPresent=true}}).Renderer);
    }

    [Fact]
    public void RejectTruncatedNAL()
    {
        Assert.Throws<InvalidDataException>(()=>MfFragment.AnnexB([0,0,0,4,124,1],Track(),false,out _));
    }

    [Fact]
    public void TrunDataOffsetSignedCtsAndBounds()
    {
        byte[] Box(string type,params byte[][] buffers)
        {
            byte[] result=[0,0,0,0,..System.Text.Encoding.ASCII.GetBytes(type),..buffers.SelectMany(b=>b)];
            BinaryPrimitives.WriteInt32BigEndian(result,result.Length);
            return result;
        }
        byte[] U(int v){byte[] b=new byte[4];BinaryPrimitives.WriteInt32BigEndian(b,v);return b;}
        byte[] Fragment(int offset) => Box("moof",Box("traf",
            Box("tfhd",U(0x20000),U(1)),Box("tfdt",U(0),U(0)),
            Box("trun",U(0x01000E01),U(2),U(offset),U(4),U(0),U(3000),U(2),U(0x10000),U(-3000))));
        var start=Fragment(0).Length+8;
        byte[] mdat=Box("mdat",new byte[6]);
        var packets=MfFragment.ReadPackets([..Fragment(start),..mdat],54321,Track());
        Assert.Equal(new MfPacket(start,4,3000,0,3000,true),packets[0]);
        Assert.Equal(new MfPacket(start+4,2,0,3000,3000,false),packets[1]);
        Assert.Throws<InvalidDataException>(()=>MfFragment.ReadPackets([..Fragment(start+1),..mdat],54321,Track()));
    }
}
