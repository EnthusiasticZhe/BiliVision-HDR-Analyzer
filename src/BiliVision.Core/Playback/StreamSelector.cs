using BiliVision.Core.Models;
using BiliVision.Core.Settings;

namespace BiliVision.Core.Playback;

public sealed record StreamSelection(DashVideoStream? Video, DashAudioStream? Audio);

public static class StreamSelector
{
    public static StreamSelection SelectStreams(
        PlayUrlResult result,
        AppSettings settings,
        int? overrideQn = null,
        int? overrideCodecid = null,
        int? overrideAudioId = null)
    {
        DashVideoStream? video = SelectVideo(result.VideoStreams, settings, overrideQn, overrideCodecid);
        DashAudioStream? audio = SelectAudio(result.AudioStreams, settings, overrideAudioId);
        return new StreamSelection(video, audio);
    }

    private static DashVideoStream? SelectVideo(
        IReadOnlyList<DashVideoStream> videos,
        AppSettings settings,
        int? overrideQn,
        int? overrideCodecid)
    {
        if (videos.Count == 0) return null;

        int targetCodec = overrideCodecid ?? (int)settings.PreferredCodec;

        if (overrideQn is int explicitQn)
        {
            var exactQn = videos.Where(v => v.Qn == explicitQn).ToList();
            if (exactQn.Count > 0)
                return PickByCodec(exactQn, targetCodec);
        }

        if (settings.PreferDolbyVisionAndHdr)
        {
            var dv = videos.Where(v => v.IsDolbyVision || v.Qn == 126).ToList();
            if (dv.Count > 0 && settings.PreferredQn >= 120)
                return PickByCodec(dv, targetCodec);

            var hdr = videos.Where(v => v.IsHdr || v.Qn == 125).ToList();
            if (hdr.Count > 0 && settings.PreferredQn >= 120)
                return PickByCodec(hdr, targetCodec);
        }

        int maxQn = overrideQn ?? settings.PreferredQn;
        var orderedQns = videos
            .Select(v => v.Qn)
            .Distinct()
            .OrderByDescending(q => q)
            .ToList();

        int chosenQn = orderedQns.FirstOrDefault(q => q <= maxQn);
        if (chosenQn == 0)
            chosenQn = orderedQns.Last();

        var candidates = videos.Where(v => v.Qn == chosenQn).ToList();
        return PickByCodec(candidates, targetCodec);
    }

    private static DashVideoStream PickByCodec(List<DashVideoStream> candidates, int preferredCodecid)
    {
        var exact = candidates.Where(c => c.Codecid == preferredCodecid).OrderByDescending(c => c.Bandwidth).FirstOrDefault();
        if (exact is not null) return exact;

        // Fallback order: HEVC (12) -> AV1 (13) -> AVC (7) -> highest bandwidth
        foreach (int fallbackCodec in new[] { 12, 13, 7 })
        {
            var match = candidates.Where(c => c.Codecid == fallbackCodec).OrderByDescending(c => c.Bandwidth).FirstOrDefault();
            if (match is not null) return match;
        }
        return candidates.OrderByDescending(c => c.Bandwidth).First();
    }

    private static DashAudioStream? SelectAudio(
        IReadOnlyList<DashAudioStream> audios,
        AppSettings settings,
        int? overrideAudioId)
    {
        if (audios.Count == 0) return null;

        int targetId = overrideAudioId ?? (int)settings.PreferredAudio;
        var exact = audios.FirstOrDefault(a => a.Id == targetId);
        if (exact is not null) return exact;

        // Priority fallback order
        int[] fallbackOrder = [30250, 30251, 30280, 30232, 30216];
        int startIdx = Array.IndexOf(fallbackOrder, targetId);
        if (startIdx >= 0)
        {
            for (int i = startIdx + 1; i < fallbackOrder.Length; i++)
            {
                var found = audios.FirstOrDefault(a => a.Id == fallbackOrder[i]);
                if (found is not null) return found;
            }
        }

        return audios.OrderByDescending(a => a.Bandwidth).First();
    }

    public static string GetQualityLabel(int qn) => qn switch
    {
        127 => "8K 超高清",
        126 => "杜比视界",
        125 => "HDR 真彩",
        120 => "4K 超清",
        116 => "1080P 60帧",
        112 => "1080P+ 高码率",
        80 => "1080P 高清",
        64 => "720P 高清",
        32 => "480P 清晰",
        16 => "360P 流畅",
        _ => $"{qn}P"
    };

    public static string GetCodecLabel(int codecid, string? codecs)
    {
        if (!string.IsNullOrWhiteSpace(codecs))
        {
            string lower = codecs.ToLowerInvariant();
            if (lower.StartsWith("dvh1") || lower.StartsWith("dvhe") || lower.Contains("dovi"))
                return $"杜比视界 ({codecs})";
            if (lower.StartsWith("av01")) return "AV1";
            if (lower.StartsWith("hev1") || lower.StartsWith("hvc1")) return "HEVC / H.265";
            if (lower.StartsWith("avc1")) return "AVC / H.264";
        }
        return codecid switch
        {
            13 => "AV1",
            12 => "HEVC",
            7 => "AVC",
            _ => $"Codec {codecid}"
        };
    }
}
