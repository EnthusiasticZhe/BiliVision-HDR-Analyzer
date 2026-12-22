using System.Buffers.Binary;
using System.Text;

namespace BiliVision.Core.Playback;

// One clear ISO-BMFF track per Bilibili DASH representation. No decoding or pixel conversion.
public sealed record MfTrackInfo(string Entry, uint Id, uint Scale, uint DefaultDuration, uint DefaultSize,
    uint DefaultFlags, int Width, int Height, int NalBytes, byte[] ParameterSets, DolbyVisionConfig? Dv,
    int SampleRate, int Channels, byte[] AudioConfig, long EditOffset)
{
    public string ContainerColor { get; init; } = "unknown";
    public bool Video => NalBytes != 0;
    public string? Renderer => Dv is { RpuPresent: true, BlPresent: true, ElPresent: false, Profile: 5 or 8 }
        ? $"dvhe.{Dv.Profile:D2}" : null;
}

public readonly record struct MfPacket(int Offset, int Size, long Pts, long Dts, long Duration, bool Key);
public static class MfFragment
{
    private readonly record struct Box(string Type, int Start, int Data, int End);
    private static InvalidDataException Bad(string s) => new("MP4: " + s);
    private static uint U(byte[] b, int p) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p, 4));
    private static int Short(byte[] b, int p) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p, 2));
    private static long Wide(byte[] b, int p) => BinaryPrimitives.ReadInt64BigEndian(b.AsSpan(p, 8));
    private static IEnumerable<Box> Boxes(byte[] b, int p, int end)
    {
        while (p < end)
        {
            if (p < 0 || end - p < 8 || end > b.Length) throw Bad("truncated box");
            long size = U(b, p); int hdr = 8;
            if (size == 1) { if (end - p < 16) throw Bad("large size"); size = Wide(b, p + 8); hdr = 16; }
            else if (size == 0) size = end - p;
            if (size < hdr || size > end - p) throw Bad($"invalid size at {p}");
            yield return new(Encoding.ASCII.GetString(b, p + 4, 4), p, p + hdr, p + (int)size);
            p += (int)size;
        }
    }
    private static Box Child(byte[] b, Box parent, string type, int skip = 0)
    {
        var box = Boxes(b, parent.Data + skip, parent.End).FirstOrDefault(x => x.Type == type);
        return box.End == 0 ? throw Bad("missing " + type) : box;
    }
    private static int Descriptor(byte[] data, ref int cursor, int end, int tag)
    {
        if (cursor >= end || data[cursor++] != tag) throw Bad("esds descriptor");
        int n = 0;
        for (int i = 0; i < 4 && cursor < end; i++)
        {
            int v = data[cursor++]; n = (n << 7) | (v & 127);
            if (v < 128 && n <= end - cursor) return cursor + n;
            if (v < 128) break;
        }
        throw Bad("esds size");
    }
    private static byte[] AudioSpecificConfig(byte[] b, Box esds)
    {
        int p = esds.Data + 4;
        int end = Descriptor(b, ref p, esds.End, 3);
        p += 2; int flags = b[p++];
        if ((flags & 128) != 0) p += 2;
        if ((flags & 64) != 0) p += 1 + b[p];
        if ((flags & 32) != 0) p += 2;
        end = Descriptor(b, ref p, end, 4);
        if (b[p] != 0x40) throw Bad("non MPEG-4 AAC");
        p += 13; end = Descriptor(b, ref p, end, 5);
        if (end - p is < 2 or > 256) throw Bad("AAC config");
        return b[p..end];
    }
    // Diagnostic read only. These are ISO BMFF values, not the Windows MF enums.
    public static string DescribeColor(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10 || !(data[..4].SequenceEqual("nclx"u8) || data[..4].SequenceEqual("nclc"u8))) return "unknown";
        int prim = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        int transfer = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        int matrix = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
        string full = data[3] == (byte)'x' && data.Length >= 11 ? (data[10] >> 7).ToString() : "?";
        string label = transfer switch { 16 => "PQ", 18 => "HLG", 1 => "BT709", _ => "" };
        return $"{Encoding.ASCII.GetString(data[..4])} primaries={prim} transfer={transfer}{label} matrix={matrix} full={full}";
    }

    public static MfTrackInfo ParseInit(byte[] b)
    {
        var moov = Child(b, new("", 0, 0, b.Length), "moov");
        var track = Child(b, moov, "trak");
        var tk = Child(b, track, "tkhd").Data;
        uint id = U(b, tk + (b[tk] == 1 ? 20 : 12));
        var mdia = Child(b, track, "mdia");
        var md = Child(b, mdia, "mdhd").Data;
        uint scale = U(b, md + (b[md] == 1 ? 20 : 12));
        if (scale == 0) throw Bad("timescale");
        var stbl = Child(b, Child(b, mdia, "minf"), "stbl");
        var stsd = Child(b, stbl, "stsd");
        var entry = Boxes(b, stsd.Data + 8, stsd.End).First();
        var trex = Child(b, Child(b, moov, "mvex"), "trex").Data;
        if (U(b, trex + 4) != id) throw Bad("track mismatch");
        long edit = 0;
        var ed = Boxes(b, track.Data, track.End).FirstOrDefault(x => x.Type == "edts");
        if (ed.End != 0)
        {
            var el = Child(b, ed, "elst").Data;
            if (U(b, el + 4) == 1) edit = Math.Max(0, b[el] == 1 ? Wide(b, el + 16) : unchecked((int)U(b, el + 12)));
        }
        int w = 0, h = 0, nal = 0, hz = 0, ch = 0;
        byte[] ps = [], asc = [];
        DolbyVisionConfig? dv = null;
        string color = "unknown";
        int e = entry.Data;
        if (entry.Type is "hvc1" or "hev1" or "dvh1" or "dvhe")
        {
            w = Short(b, e + 24); h = Short(b, e + 26);
            if (w == 0 || h == 0) throw Bad("dimensions");
            var config = Child(b, entry, "hvcC", 78);
            foreach (var c in Boxes(b, e + 78, entry.End))
                if (c.Type is "dvcC" or "dvvC") dv = DolbyVisionMetadataParser.ParseFromInitBytes(b.AsSpan(c.Start, c.End - c.Start));
                else if (c.Type == "colr") color = DescribeColor(b.AsSpan(c.Data, c.End - c.Data));
            int p = config.Data + 21;
            nal = 1 + (b[p++] & 3);
            int arrays = b[p++];
            using var stream = new MemoryStream();
            for (int i = 0; i < arrays; i++)
            {
                int type = b[p++] & 63;
                int count = Short(b, p); p += 2;
                for (int j = 0; j < count; j++)
                {
                    int len = Short(b, p); p += 2;
                    if (len < 2 || p + len > config.End) throw Bad("hvcC NAL");
                    if (type is 32 or 33 or 34 or 39 or 40)
                    {
                        stream.Write([0, 0, 0, 1]);
                        stream.Write(b, p, len);
                    }
                    p += len;
                }
            }
            ps = stream.ToArray();
        }
        else if (entry.Type == "mp4a")
        {
            asc = AudioSpecificConfig(b, Child(b, entry, "esds", 28));
            hz = Short(b, e + 24); ch = Short(b, e + 16);
            int[] rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
            int idx = (asc[0] & 7) * 2 + (asc[1] >> 7);
            int channels = (asc[1] >> 3) & 15;
            if ((asc[0] >> 3) != 2 || idx >= rates.Length || channels is < 1 or > 6) throw Bad("requires AAC-LC");
            hz = rates[idx]; ch = channels;
        }
        else throw Bad("unsupported sample entry " + entry.Type);
        return new MfTrackInfo(entry.Type, id, scale, U(b, trex + 12), U(b, trex + 16), U(b, trex + 20), w, h, nal, ps, dv, hz, ch, asc, edit) { ContainerColor = color };
    }

    public static List<MfPacket> ReadPackets(byte[] b, long fileOffset, MfTrackInfo info)
    {
        var result = new List<MfPacket>();
        var boxes = Boxes(b, 0, b.Length).ToList();
        foreach (var moof in boxes.Where(x => x.Type == "moof"))
        {
            var mdat = boxes.FirstOrDefault(x => x.Type == "mdat" && x.Start >= moof.End);
            if (mdat.End == 0) throw Bad("missing mdat");
            var traf = Child(b, moof, "traf");
            if (Boxes(b, traf.Data, traf.End).Any(x => x.Type == "senc")) throw Bad("encrypted track");
            var tf = Child(b, traf, "tfhd");
            int p = tf.Data;
            uint Next() { uint v = U(b, p); p += 4; return v; }
            uint f = Next();
            if (Next() != info.Id) throw Bad("tfhd track");
            long start = moof.Start;
            if ((f & 1) != 0) { start = checked(Wide(b, p) - fileOffset); p += 8; }
            if ((f & 2) != 0) p += 4;
            uint defDur = (f & 8) != 0 ? Next() : info.DefaultDuration;
            uint defSize = (f & 16) != 0 ? Next() : info.DefaultSize;
            uint defFlags = (f & 32) != 0 ? Next() : info.DefaultFlags;
            if (p > tf.End) throw Bad("tfhd size");
            int td = Child(b, traf, "tfdt").Data;
            long dts = checked((b[td] == 1 ? Wide(b, td + 4) : U(b, td + 4)) - info.EditOffset);
            int offset = mdat.Data;
            foreach (var run in Boxes(b, traf.Data, traf.End).Where(x => x.Type == "trun"))
            {
                p = run.Data; uint flags = Next(), count = Next();
                if (count > 100000 || result.Count + count > 100000) throw Bad("sample count");
                if ((flags & 1) != 0) offset = checked((int)(start + unchecked((int)Next())));
                uint first = (flags & 4) != 0 ? Next() : defFlags;
                for (int i = 0; i < count; i++)
                {
                    uint dur = (flags & 256) != 0 ? Next() : defDur;
                    int size = checked((int)((flags & 512) != 0 ? Next() : defSize));
                    uint sf = (flags & 1024) != 0 ? Next() : (i == 0 ? first : defFlags);
                    long cto = (flags & 2048) != 0 ? Next() : 0;
                    if ((flags >> 24) == 1) cto = unchecked((int)cto);
                    if (p > run.End || dur == 0 || size < 1 || offset < mdat.Data || size > mdat.End - offset) throw Bad("sample bounds");
                    result.Add(new(offset, size, checked(dts + cto), dts, dur, (sf & 0x10000) == 0));
                    dts = checked(dts + dur); offset += size;
                }
            }
        }
        if (result.Count == 0) throw Bad("no packets");
        return result;
    }

    // Change only the length prefixes. Preserve all NALs, including prefix/suffix SEI and RPU.
    public static byte[] AnnexB(ReadOnlySpan<byte> sample, MfTrackInfo info, bool key, out int rpus)
    {
        rpus = 0;
        int n = info.NalBytes;
        if (n is < 1 or > 4) throw Bad("NAL length size");
        int length = key ? info.ParameterSets.Length : 0;
        int NextSize(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < n) throw Bad("missing NAL size");
            int len = 0;
            for (int i = 0; i < n; i++) len = checked(len * 256 + bytes[i]);
            if (len < 2 || len > bytes.Length - n) throw Bad("invalid NAL size");
            return len;
        }
        for (var s = sample; !s.IsEmpty;)
        {
            int len = NextSize(s);
            if (((s[n] >> 1) & 63) == 62) rpus++;
            length = checked(length + 4 + len); s = s[(n + len)..];
        }
        byte[] frame = GC.AllocateUninitializedArray<byte>(length);
        int p = 0;
        if (key) { info.ParameterSets.CopyTo(frame, 0); p = info.ParameterSets.Length; }
        while (!sample.IsEmpty)
        {
            int len = NextSize(sample);
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(p), 1);
            sample.Slice(n, len).CopyTo(frame.AsSpan(p + 4));
            p += 4 + len; sample = sample[(n + len)..];
        }
        return frame;
    }
}
