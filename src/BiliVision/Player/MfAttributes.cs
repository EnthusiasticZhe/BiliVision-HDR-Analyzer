using System.Runtime.InteropServices;
using Windows.Media.MediaProperties;
using WinRT;

namespace BiliVision.Player;

internal static class MfAttributes
{
    // SDK mfapi.h. Renderer keys use dvhe.xx even when ISO BMFF stsd is hvc1 or dvh1.
    internal static readonly Guid Renderer = new("8437d4b9-d448-4fcd-9b6b-839bf96c7798");
    internal static readonly Guid Nal = new("ed336efd-244f-428d-9153-28f399458890");
    internal static readonly Guid Order = new("f13bbe3c-36d4-410a-b985-7a951a1e6294");
    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaTypeFromProperties(nint props, out nint type);

    internal static VideoEncodingProperties Video(uint w, uint h, uint numerator, uint denominator, string profile)
    {
        if (profile is not ("dvhe.05" or "dvhe.08")) throw new NotSupportedException(profile);
        var v = new VideoEncodingProperties { Subtype = "HEVC", Width = w, Height = h };
        v.FrameRate.Numerator = numerator; v.FrameRate.Denominator = denominator;
        v.PixelAspectRatio.Numerator = 1; v.PixelAspectRatio.Denominator = 1;
        v.Properties[Renderer] = profile;
        v.Properties[Nal] = 62u;
        v.Properties[Order] = 1u;
        return v;
    }

    // These attributes belong to the reported track, not the post-decoder image.
    internal static string EncodedColor(VideoEncodingProperties v)
    {
        string Read(string id)
        {
            try { return v.Properties.TryGetValue(new Guid(id), out var x) && x is uint u ? u.ToString() : "?"; }
            catch { return "?"; }
        }
        var transfer = Read("5fb0fce9-be5c-4935-a811-ec838f8eed93");
        var name = transfer switch { "15" => "PQ", "16" => "HLG", "5" => "BT709", "1" => "linear", "7" => "sRGB", _ => "" };
        return $"transfer={transfer}{name} primaries={Read("dbfbe4d7-0740-4ee0-8192-850ab0e21935")} " +
            $"matrix={Read("3e23d450-2c75-4d25-a00e-b91670d12327")} range={Read("c21b8ee5-b956-4071-8daf-325edf5cab11")} " +
            $"MaxCLL={Read("50253128-c110-4de4-98ae-46a324fae6da")} MaxFALL={Read("58d4bf57-6f52-4733-a195-a9e29ecf9e27")} " +
            $"masterMax={Read("d6c6b997-272f-4ca1-8d00-8042111a0ff6")} masterMinRaw={Read("839a4460-4e7e-4b4f-ae79-cc08905c7b27")}";
    }

    // Query the actual IMFMediaType converted by Windows. This does not prove downstream activation.
    internal static unsafe string ReadBack(VideoEncodingProperties v)
    {
        var obj = ((IWinRTObject)v).NativeObject;
        int hr = MFCreateMediaTypeFromProperties(obj.ThisPtr, out var mt);
        GC.KeepAlive(obj);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        try
        {
            var table = *(nint**)mt;
            var getString = (delegate* unmanaged[Stdcall]<nint, Guid*, char*, uint, uint*, int>)table[12];
            var getUInt = (delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)table[7];
            Guid renderer = Renderer, nal = Nal, order = Order;
            char* text = stackalloc char[64];
            uint n = 0, a = 0, b = 0;
            int r = getString(mt, &renderer, text, 64, &n);
            int x = getUInt(mt, &nal, &a), y = getUInt(mt, &order, &b);
            return $"profile={(r < 0 ? $"0x{r:X8}" : new string(text, 0, (int)n))} NAL={(x < 0 ? $"0x{x:X8}" : a.ToString())} order={(y < 0 ? $"0x{y:X8}" : b.ToString())}";
        }
        finally { Marshal.Release(mt); }
    }
}
