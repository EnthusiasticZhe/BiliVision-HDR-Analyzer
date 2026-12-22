using System.Buffers.Binary;

namespace BiliVision.Core.Playback;

public sealed record DolbyVisionConfig(
    string BoxType,
    int VersionMajor,
    int VersionMinor,
    int Profile,
    int Level,
    bool RpuPresent,
    bool ElPresent,
    bool BlPresent,
    int BlSignalCompatibilityId)
{
    public string ProfileLabel => (Profile, BlSignalCompatibilityId) switch
    {
        (8, 1) => "Profile 8.1 (HDR10 兼容)",
        (8, 2) => "Profile 8.2 (SDR 兼容)",
        (8, 4) => "Profile 8.4 (HLG 兼容)",
        (5, _) => "Profile 5 (IPTPQc2 专有)",
        (7, 6) => "Profile 7 (双层蓝光 · HDR10 兼容)",
        (7, _) => "Profile 7 (双层蓝光)",
        (4, _) => "Profile 4",
        _ when BlSignalCompatibilityId > 0 => $"Profile {Profile}.{BlSignalCompatibilityId}",
        _ => $"Profile {Profile}"
    };

    public string LayersSummary =>
        $"RPU {(RpuPresent ? "有" : "无")} · BL {(BlPresent ? "有" : "无")} · EL {(ElPresent ? "有" : "无")}";
}

/// <summary>
/// Parses ISO-BMFF Dolby Vision configuration boxes (dvcC / dvvC / dvwC) from MP4 init segments
/// and provides SMPTE ST.2084 PQ EOTF luminance conversions for live RPU L1 telemetry.
/// </summary>
public static class DolbyVisionMetadataParser
{
    private const double M1 = 2610.0 / 16384.0;
    private const double M2 = (2523.0 / 4096.0) * 128.0;
    private const double C1 = 3424.0 / 4096.0;
    private const double C2 = (2413.0 / 4096.0) * 32.0;
    private const double C3 = (2392.0 / 4096.0) * 32.0;

    /// <summary>
    /// Converts a normalized ST.2084 PQ signal value [0..1] (such as mpv's max-pq-y / avg-pq-y
    /// from Dolby Vision RPU L1 metadata) to absolute luminance in nits (cd/m²).
    /// </summary>
    public static double PqCodeToNits(double pq)
    {
        if (double.IsNaN(pq) || double.IsInfinity(pq) || pq <= 0.0) return 0.0;
        double e = Math.Clamp(pq, 0.0, 1.0);
        double n = Math.Pow(e, 1.0 / M2);
        double num = Math.Max(n - C1, 0.0);
        double den = C2 - C3 * n;
        if (den <= 1e-12) return 10000.0;
        return 10000.0 * Math.Pow(num / den, 1.0 / M1);
    }

    /// <summary>
    /// Scans an MP4 initialization segment (ftyp + moov) for a dvcC / dvvC / dvwC box and parses
    /// the Dolby Vision profile, level, RPU/EL/BL flags, and base-layer compatibility ID.
    /// </summary>
    public static DolbyVisionConfig? ParseFromInitBytes(ReadOnlySpan<byte> initBytes)
    {
        if (initBytes.Length < 13) return null;

        for (int i = 0; i <= initBytes.Length - 13; i++)
        {
            if (initBytes[i + 4] != (byte)'d' || initBytes[i + 5] != (byte)'v' || initBytes[i + 7] != (byte)'C')
                continue;

            byte third = initBytes[i + 6];
            if (third is not ((byte)'c' or (byte)'v' or (byte)'w'))
                continue;

            uint boxSize = BinaryPrimitives.ReadUInt32BigEndian(initBytes.Slice(i, 4));
            // Standard Dolby Vision Configuration Box is 32 bytes (8-byte header + 24-byte payload),
            // though minimally 13 bytes suffices for the 5-byte core fields.
            if (boxSize < 13 || boxSize > 128 || i + (int)boxSize > initBytes.Length)
                continue;

            int payload = i + 8;
            int verMajor = initBytes[payload];
            int verMinor = initBytes[payload + 1];
            ushort flagsWord = BinaryPrimitives.ReadUInt16BigEndian(initBytes.Slice(payload + 2, 2));
            byte compatByte = initBytes[payload + 4];

            int profile = (flagsWord >> 9) & 0x7F;
            int level = (flagsWord >> 3) & 0x3F;
            bool rpuPresent = ((flagsWord >> 2) & 1) != 0;
            bool elPresent = ((flagsWord >> 1) & 1) != 0;
            bool blPresent = (flagsWord & 1) != 0;
            int blCompat = (compatByte >> 4) & 0x0F;

            // Basic sanity validation against false-positive byte sequences
            if (verMajor > 4 || profile > 20 || level > 31)
                continue;

            string boxType = third switch
            {
                (byte)'c' => "dvcC",
                (byte)'v' => "dvvC",
                _ => "dvwC"
            };

            return new DolbyVisionConfig(
                BoxType: boxType,
                VersionMajor: verMajor,
                VersionMinor: verMinor,
                Profile: profile,
                Level: level,
                RpuPresent: rpuPresent,
                ElPresent: elPresent,
                BlPresent: blPresent,
                BlSignalCompatibilityId: blCompat);
        }

        return null;
    }
}
