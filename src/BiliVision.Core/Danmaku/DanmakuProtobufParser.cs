using BiliVision.Core.Models;

namespace BiliVision.Core.Danmaku;

/// <summary>
/// Zero-dependency binary Protobuf reader for Bilibili dm/web/seg.so (DmSegMobileReply).
/// </summary>
public static class DanmakuProtobufParser
{
    public static List<DanmakuItem> ParseSegReply(ReadOnlySpan<byte> payload)
    {
        var items = new List<DanmakuItem>(256);
        int pos = 0;
        while (pos < payload.Length)
        {
            if (!TryReadVarint(payload, ref pos, out ulong tag)) break;
            int fieldNumber = (int)(tag >> 3);
            int wireType = (int)(tag & 0x07);

            if (fieldNumber == 1 && wireType == 2)
            {
                if (!TryReadBytes(payload, ref pos, out var elemSlice)) break;
                var item = ParseDanmakuElem(elemSlice);
                if (!string.IsNullOrWhiteSpace(item.Content))
                {
                    items.Add(item);
                }
            }
            else
            {
                if (!SkipField(payload, ref pos, wireType)) break;
            }
        }

        items.Sort(static (a, b) => a.ProgressMs.CompareTo(b.ProgressMs));
        return items;
    }

    private static DanmakuItem ParseDanmakuElem(ReadOnlySpan<byte> elem)
    {
        long id = 0;
        int progressMs = 0;
        int mode = 1;
        int fontSize = 25;
        uint color = 0xFFFFFF;
        string content = string.Empty;
        int weight = 0;

        int pos = 0;
        while (pos < elem.Length)
        {
            if (!TryReadVarint(elem, ref pos, out ulong tag)) break;
            int fieldNumber = (int)(tag >> 3);
            int wireType = (int)(tag & 0x07);

            switch (fieldNumber)
            {
                case 1 when wireType == 0:
                    if (TryReadVarint(elem, ref pos, out ulong v1)) id = (long)v1;
                    break;
                case 2 when wireType == 0:
                    if (TryReadVarint(elem, ref pos, out ulong v2)) progressMs = (int)v2;
                    break;
                case 3 when wireType == 0:
                    if (TryReadVarint(elem, ref pos, out ulong v3)) mode = (int)v3;
                    break;
                case 4 when wireType == 0:
                    if (TryReadVarint(elem, ref pos, out ulong v4)) fontSize = (int)v4;
                    break;
                case 5 when wireType == 0:
                    if (TryReadVarint(elem, ref pos, out ulong v5)) color = (uint)v5;
                    break;
                case 7 when wireType == 2:
                    if (TryReadBytes(elem, ref pos, out var strBytes))
                        content = System.Text.Encoding.UTF8.GetString(strBytes);
                    break;
                case 11 when wireType == 0:
                    if (TryReadVarint(elem, ref pos, out ulong v11)) weight = (int)v11;
                    break;
                default:
                    if (!SkipField(elem, ref pos, wireType)) return new DanmakuItem(id, progressMs, mode, fontSize, color, content, weight);
                    break;
            }
        }

        return new DanmakuItem(id, progressMs, mode, fontSize, color, content, weight);
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < data.Length && shift < 64)
        {
            byte b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static bool TryReadBytes(ReadOnlySpan<byte> data, ref int pos, out ReadOnlySpan<byte> slice)
    {
        slice = default;
        if (!TryReadVarint(data, ref pos, out ulong length)) return false;
        if (length > (ulong)(data.Length - pos)) return false;
        slice = data.Slice(pos, (int)length);
        pos += (int)length;
        return true;
    }

    private static bool SkipField(ReadOnlySpan<byte> data, ref int pos, int wireType)
    {
        switch (wireType)
        {
            case 0:
                return TryReadVarint(data, ref pos, out _);
            case 1:
                if (pos + 8 > data.Length) return false;
                pos += 8;
                return true;
            case 2:
                return TryReadBytes(data, ref pos, out _);
            case 5:
                if (pos + 4 > data.Length) return false;
                pos += 4;
                return true;
            default:
                return false;
        }
    }
}
