using System.Buffers.Binary;

namespace BiliVision.Core.Playback;

public readonly record struct SidxSegment(long StartByte, long EndByte, uint DurationTicks);

public sealed record SidxTable(uint Timescale, ulong EarliestPresentationTime, IReadOnlyList<SidxSegment> Segments);

/// <summary>
/// Parses an ISO/IEC 14496-12 'sidx' (Segment Index) box into exact byte ranges and tick durations
/// so DASH SegmentTemplate + SegmentTimeline manifests can be generated reliably for Windows MF.
/// </summary>
public static class SidxParser
{
    public static bool TryParseByteRange(string? range, out long start, out long end)
    {
        start = 0;
        end = 0;
        if (string.IsNullOrWhiteSpace(range)) return false;
        int dash = range.IndexOf('-');
        if (dash <= 0 || dash >= range.Length - 1) return false;
        return long.TryParse(range.AsSpan(0, dash).Trim(), out start) &&
               long.TryParse(range.AsSpan(dash + 1).Trim(), out end) &&
               start >= 0 &&
               end >= start;
    }

    public static SidxTable? Parse(ReadOnlySpan<byte> sidxBytes, long sidxEndByteInclusive)
    {
        if (sidxBytes.Length < 32) return null;

        // Locate 'sidx' box header (normally at offset 0).
        int pos = 0;
        while (pos + 8 <= sidxBytes.Length)
        {
            uint boxSize = BinaryPrimitives.ReadUInt32BigEndian(sidxBytes.Slice(pos, 4));
            if (sidxBytes[pos + 4] == (byte)'s' &&
                sidxBytes[pos + 5] == (byte)'i' &&
                sidxBytes[pos + 6] == (byte)'d' &&
                sidxBytes[pos + 7] == (byte)'x')
            {
                break;
            }
            if (boxSize < 8 || pos + boxSize > sidxBytes.Length) return null;
            pos += (int)boxSize;
        }

        if (pos + 32 > sidxBytes.Length) return null;

        if (pos + BinaryPrimitives.ReadUInt32BigEndian(sidxBytes.Slice(pos, 4)) != sidxBytes.Length) return null;
        byte version = sidxBytes[pos + 8];
        if (version > 1) return null;
        uint timescale = BinaryPrimitives.ReadUInt32BigEndian(sidxBytes.Slice(pos + 16, 4));
        if (timescale == 0) return null;

        ulong earliestPts;
        ulong firstOffset;
        int cursor;
        if (version == 0)
        {
            earliestPts = BinaryPrimitives.ReadUInt32BigEndian(sidxBytes.Slice(pos + 20, 4));
            firstOffset = BinaryPrimitives.ReadUInt32BigEndian(sidxBytes.Slice(pos + 24, 4));
            cursor = pos + 28;
        }
        else
        {
            if (pos + 40 > sidxBytes.Length) return null;
            earliestPts = BinaryPrimitives.ReadUInt64BigEndian(sidxBytes.Slice(pos + 20, 8));
            firstOffset = BinaryPrimitives.ReadUInt64BigEndian(sidxBytes.Slice(pos + 28, 8));
            cursor = pos + 36;
        }

        if (cursor + 4 > sidxBytes.Length) return null;
        ushort refCount = BinaryPrimitives.ReadUInt16BigEndian(sidxBytes.Slice(cursor + 2, 2));
        cursor += 4;
        if (refCount == 0 || cursor + refCount * 12 > sidxBytes.Length) return null;

        var segments = new List<SidxSegment>(refCount);
        long bytePos = checked(sidxEndByteInclusive + 1L + (long)firstOffset);

        for (int i = 0; i < refCount; i++)
        {
            uint word1 = BinaryPrimitives.ReadUInt32BigEndian(sidxBytes.Slice(cursor, 4));
            uint duration = BinaryPrimitives.ReadUInt32BigEndian(sidxBytes.Slice(cursor + 4, 4));
            cursor += 12;

            uint refSize = word1 & 0x7FFF_FFFFu;
            if ((word1 & 0x80000000u) != 0 || refSize == 0 || duration == 0) return null;

            long segStart = bytePos;
            long segEnd = checked(bytePos + refSize - 1L);
            segments.Add(new SidxSegment(segStart, segEnd, duration));
            bytePos = checked(segEnd + 1L);
        }

        return segments.Count > 0 ? new SidxTable(timescale, earliestPts, segments) : null;
    }
}
