using BiliVision.Player;
using BiliVision.Core.Playback;
using Windows.Media.Core;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

[DllImport("mfplat.dll")] static extern int MFStartup(uint version,uint flags);
[DllImport("mfplat.dll")] static extern int MFShutdown();
Marshal.ThrowExceptionForHR(MFStartup(0x20070,1));
try
{
    if(args.Length==5 && args[0]=="--range-test")
    {
        var v=new BiliVision.Core.Models.DashVideoStream{BaseUrl=args[1]+"/v",InitializationRange="0-"+(int.Parse(args[2])-1),IndexRange=args[2]+"-"+args[3]};
        var a=new BiliVision.Core.Models.DashAudioStream{BaseUrl=args[1]+"/a",InitializationRange="0-"+(int.Parse(args[4].Split('-')[0])-1),IndexRange=args[4]};
        using var src=await MfSampleSource.OpenAsync(v,a,Console.WriteLine,default);
        if(!src.HasAudio||src.Info.Renderer!="dvhe.08")throw new Exception("bad track");
        using var tr=await MfDashTrack.OpenAsync(v.AllUrls(),v.InitializationRange,v.IndexRange,true,Console.WriteLine,default);
        while(await tr.ReadAsync(default) is {} packet)
        {
            var sample=MediaStreamSample.CreateFromBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(packet.Bytes),TimeSpan.FromTicks(packet.Pts));
            sample.Duration=TimeSpan.FromTicks(packet.Duration);
            sample.KeyFrame=packet.Key;
            sample.DecodeTimestamp=TimeSpan.FromTicks(packet.Dts);
            sample.Discontinuous=packet.Discontinuity;
        }
        if(tr.Frames!=72 || tr.Rpus==0)throw new Exception("missing packets");
        foreach(int second in new[]{2,0,1})
        {
            var start=await tr.SeekAsync(second*10000000L,default);
            var key=await tr.ReadAsync(default);
            if(key is not {Discontinuity:true,Key:true} || key.Pts!=start)throw new Exception("seek failed");
            Console.WriteLine($"seek to {second}s -> {start}");
        }
        Console.WriteLine("source read and seek test passed");
        return;
    }
    foreach(string profile in new[]{"dvhe.05","dvhe.08"})
    {
        var props=MfAttributes.Video(1920,1080,24000,1001,profile);
        props.Properties[new Guid("5fb0fce9-be5c-4935-a811-ec838f8eed93")]=16u;
        var color=MfAttributes.EncodedColor(props);
        if(!color.Contains("transfer=16HLG")) throw new InvalidDataException(color);
        Console.WriteLine("Test MF attributes: "+color);
        var descriptor=new VideoStreamDescriptor(props);
        var source=new MediaStreamSource(descriptor);
        var read=MfAttributes.ReadBack(descriptor.EncodingProperties);
        Console.WriteLine("IMFMediaType: "+read);
        if(read!=$"profile={profile} NAL=62 order=1")throw new Exception("attribute roundtrip failed");
        GC.KeepAlive(source);
    }
}
finally{MFShutdown();}
foreach(var path in args)
{
    var data=File.ReadAllBytes(path);
    int ix=data.AsSpan().IndexOf("sidx"u8)-4;
    var t=MfFragment.ParseInit(data[..ix]);
    int size=(int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(ix));
    var table=SidxParser.Parse(data.AsSpan(ix,size),ix+size-1)!;
    int count=0, rpus=0;
    using var output=new MemoryStream();
    foreach(var seg in table.Segments)
    {
        var b=data[(int)seg.StartByte..(int)(seg.EndByte+1)];
        foreach(var p in MfFragment.ReadPackets(b,seg.StartByte,t))
        {
            int n=0;
            if(t.Video)output.Write(MfFragment.AnnexB(b.AsSpan(p.Offset,p.Size),t,p.Key,out n));
            count++; rpus+=n;
        }
    }
    if(count==0)throw new Exception("empty");
    Console.WriteLine($"{t.Entry} {t.Width}x{t.Height} {t.SampleRate}Hz {t.Channels}ch samples={count} RPU={rpus} bytes={output.Length}");
    if(t.Video)File.WriteAllBytes(path+".hevc",output.ToArray());
}
