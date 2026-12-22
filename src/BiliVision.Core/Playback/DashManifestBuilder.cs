using System.Globalization;
using System.Security;
using System.Text;
using BiliVision.Core.Models;

namespace BiliVision.Core.Playback;

/// <summary>
/// Builds standards-compliant MPEG-DASH MPD manifests for Bilibili DASH streams,
/// supporting both SegmentTemplate+SegmentTimeline (preferred for Windows MF AdaptiveMediaSource)
/// and SegmentBase fallback.
/// </summary>
public static class DashManifestBuilder
{
    public static string BuildMpd(
        DashVideoStream video,
        DashAudioStream? audio,
        long durationMs,
        string videoProxyUrl,
        string? audioProxyUrl)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (string.IsNullOrWhiteSpace(videoProxyUrl))
            throw new ArgumentException("Video proxy URL is required.", nameof(videoProxyUrl));

        double durationSec = durationMs > 0 ? Math.Max(1.0, durationMs / 1000.0) : 1.0;
        string isoDuration = $"PT{durationSec.ToString("0.###", CultureInfo.InvariantCulture)}S";

        string videoMime = NormalizeMime(video.MimeType, "video/mp4");
        string videoCodecs = string.IsNullOrWhiteSpace(video.Codecs) ? "hvc1.1.6.L150.90" : video.Codecs.Trim();
        int width = video.Width > 0 ? video.Width : 3840;
        int height = video.Height > 0 ? video.Height : 2160;
        long videoBw = video.Bandwidth > 0 ? video.Bandwidth : 8_000_000;
        string? frameRate = string.IsNullOrWhiteSpace(video.FrameRate) ? null : video.FrameRate.Trim();

        var sb = new StringBuilder(1024);
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.Append("<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" type=\"static\" ");
        sb.Append("mediaPresentationDuration=\"").Append(isoDuration).Append("\" ");
        sb.Append("minBufferTime=\"PT1.5S\" ");
        sb.AppendLine("profiles=\"urn:mpeg:dash:profile:isoff-on-demand:2011\">");
        sb.Append("  <Period id=\"0\" duration=\"").Append(isoDuration).AppendLine("\">");

        // Video AdaptationSet
        sb.Append("    <AdaptationSet id=\"0\" contentType=\"video\" mimeType=\"")
            .Append(Escape(videoMime))
            .AppendLine("\" segmentAlignment=\"true\" startWithSAP=\"1\">");
        sb.Append("      <Representation id=\"v").Append(video.Qn).Append('"')
            .Append(" codecs=\"").Append(Escape(videoCodecs)).Append('"')
            .Append(" width=\"").Append(width).Append('"')
            .Append(" height=\"").Append(height).Append('"');
        if (frameRate is not null)
            sb.Append(" frameRate=\"").Append(Escape(frameRate)).Append('"');
        sb.Append(" bandwidth=\"").Append(videoBw).AppendLine("\">");
        sb.Append("        <BaseURL>").Append(Escape(videoProxyUrl)).AppendLine("</BaseURL>");
        AppendSegmentBase(sb, video.InitializationRange, video.IndexRange);
        sb.AppendLine("      </Representation>");
        sb.AppendLine("    </AdaptationSet>");

        // Audio AdaptationSet (optional)
        if (audio is not null && !string.IsNullOrWhiteSpace(audioProxyUrl))
        {
            string audioMime = NormalizeMime(audio.MimeType, "audio/mp4");
            string audioCodecs = NormalizeAudioCodecs(audio);
            long audioBw = audio.Bandwidth > 0 ? audio.Bandwidth : 192_000;

            sb.Append("    <AdaptationSet id=\"1\" contentType=\"audio\" mimeType=\"")
                .Append(Escape(audioMime))
                .AppendLine("\" segmentAlignment=\"true\" startWithSAP=\"1\">");
            sb.Append("      <Representation id=\"a").Append(audio.Id).Append('"');
            if (!string.IsNullOrWhiteSpace(audioCodecs))
                sb.Append(" codecs=\"").Append(Escape(audioCodecs)).Append('"');
            sb.Append(" bandwidth=\"").Append(audioBw).AppendLine("\">");
            sb.Append("        <BaseURL>").Append(Escape(audioProxyUrl)).AppendLine("</BaseURL>");
            AppendSegmentBase(sb, audio.InitializationRange, audio.IndexRange);
            sb.AppendLine("      </Representation>");
            sb.AppendLine("    </AdaptationSet>");
        }

        sb.AppendLine("  </Period>");
        sb.AppendLine("</MPD>");
        return sb.ToString();
    }

    /// <summary>
    /// Builds an ISO-BMFF SegmentTemplate + SegmentTimeline MPD using pre-parsed sidx tables.
    /// Every segment maps to a discrete HTTP 200 URL so Windows AdaptiveMediaSource never
    /// hits byte-range sidx parser limitations on large 4K Dolby Vision chunks.
    /// </summary>
    public static string BuildSegmentTemplateMpd(
        DashVideoStream video,
        SidxTable videoSidx,
        string videoInitUrl,
        string videoMediaTemplateUrl,
        DashAudioStream? audio,
        SidxTable? audioSidx,
        string? audioInitUrl,
        string? audioMediaTemplateUrl,
        long durationMs)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(videoSidx);

        double sidxDurSec = videoSidx.Segments.Sum(s => (double)s.DurationTicks) / videoSidx.Timescale;
        double durationSec = durationMs > 0 ? Math.Max(durationMs / 1000.0, sidxDurSec) : Math.Max(1.0, sidxDurSec);
        string isoDuration = $"PT{durationSec.ToString("0.###", CultureInfo.InvariantCulture)}S";

        string videoMime = NormalizeMime(video.MimeType, "video/mp4");
        string videoCodecs = string.IsNullOrWhiteSpace(video.Codecs) ? "hvc1.1.6.L150.90" : video.Codecs.Trim();
        int width = video.Width > 0 ? video.Width : 3840;
        int height = video.Height > 0 ? video.Height : 2160;
        long videoBw = video.Bandwidth > 0 ? video.Bandwidth : 8_000_000;
        string? frameRate = string.IsNullOrWhiteSpace(video.FrameRate) ? null : video.FrameRate.Trim();

        var sb = new StringBuilder(2048);
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.Append("<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" type=\"static\" ");
        sb.Append("mediaPresentationDuration=\"").Append(isoDuration).Append("\" ");
        sb.Append("minBufferTime=\"PT2S\" ");
        sb.AppendLine("profiles=\"urn:mpeg:dash:profile:isoff-live:2011\">");
        sb.Append("  <Period id=\"0\" duration=\"").Append(isoDuration).AppendLine("\">");

        // Video AdaptationSet
        sb.Append("    <AdaptationSet id=\"0\" contentType=\"video\" mimeType=\"")
            .Append(Escape(videoMime))
            .AppendLine("\" segmentAlignment=\"true\" startWithSAP=\"1\">");
        sb.Append("      <Representation id=\"v").Append(video.Qn).Append('"')
            .Append(" codecs=\"").Append(Escape(videoCodecs)).Append('"')
            .Append(" width=\"").Append(width).Append('"')
            .Append(" height=\"").Append(height).Append('"');
        if (frameRate is not null)
            sb.Append(" frameRate=\"").Append(Escape(frameRate)).Append('"');
        sb.Append(" bandwidth=\"").Append(videoBw).AppendLine("\">");
        AppendSegmentTemplate(sb, videoSidx, videoInitUrl, videoMediaTemplateUrl);
        sb.AppendLine("      </Representation>");
        sb.AppendLine("    </AdaptationSet>");

        // Audio AdaptationSet
        if (audio is not null && audioSidx is not null &&
            !string.IsNullOrWhiteSpace(audioInitUrl) &&
            !string.IsNullOrWhiteSpace(audioMediaTemplateUrl))
        {
            string audioMime = NormalizeMime(audio.MimeType, "audio/mp4");
            string audioCodecs = NormalizeAudioCodecs(audio);
            long audioBw = audio.Bandwidth > 0 ? audio.Bandwidth : 192_000;

            sb.Append("    <AdaptationSet id=\"1\" contentType=\"audio\" mimeType=\"")
                .Append(Escape(audioMime))
                .AppendLine("\" segmentAlignment=\"true\" startWithSAP=\"1\">");
            sb.Append("      <Representation id=\"a").Append(audio.Id).Append('"');
            if (!string.IsNullOrWhiteSpace(audioCodecs))
                sb.Append(" codecs=\"").Append(Escape(audioCodecs)).Append('"');
            sb.Append(" bandwidth=\"").Append(audioBw).AppendLine("\">");
            AppendSegmentTemplate(sb, audioSidx, audioInitUrl, audioMediaTemplateUrl);
            sb.AppendLine("      </Representation>");
            sb.AppendLine("    </AdaptationSet>");
        }

        sb.AppendLine("  </Period>");
        sb.AppendLine("</MPD>");
        return sb.ToString();
    }

    private static void AppendSegmentTemplate(StringBuilder sb, SidxTable sidx, string initUrl, string mediaTemplateUrl)
    {
        sb.Append("        <SegmentTemplate timescale=\"").Append(sidx.Timescale).Append('"')
            .Append(" initialization=\"").Append(Escape(initUrl)).Append('"')
            .Append(" media=\"").Append(Escape(mediaTemplateUrl)).Append('"')
            .AppendLine(" startNumber=\"1\">");
        sb.AppendLine("          <SegmentTimeline>");

        int i = 0;
        var segs = sidx.Segments;
        while (i < segs.Count)
        {
            uint d = segs[i].DurationTicks;
            int repeat = 0;
            while (i + 1 + repeat < segs.Count && segs[i + 1 + repeat].DurationTicks == d)
                repeat++;

            sb.Append("            <S");
            if (i == 0)
                sb.Append(" t=\"").Append(sidx.EarliestPresentationTime).Append('"');
            sb.Append(" d=\"").Append(d).Append('"');
            if (repeat > 0)
                sb.Append(" r=\"").Append(repeat).Append('"');
            sb.AppendLine(" />");

            i += 1 + repeat;
        }

        sb.AppendLine("          </SegmentTimeline>");
        sb.AppendLine("        </SegmentTemplate>");
    }

    private static void AppendSegmentBase(StringBuilder sb, string? initRange, string? indexRange)
    {
        bool hasInit = !string.IsNullOrWhiteSpace(initRange);
        bool hasIndex = !string.IsNullOrWhiteSpace(indexRange);
        if (!hasInit && !hasIndex) return;

        sb.Append("        <SegmentBase");
        if (hasIndex)
            sb.Append(" indexRange=\"").Append(Escape(indexRange!.Trim())).Append('"');
        if (hasInit)
        {
            sb.AppendLine(">");
            sb.Append("          <Initialization range=\"").Append(Escape(initRange!.Trim())).AppendLine("\" />");
            sb.AppendLine("        </SegmentBase>");
        }
        else
        {
            sb.AppendLine(" />");
        }
    }

    private static string NormalizeMime(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        int semi = raw.IndexOf(';');
        string clean = semi >= 0 ? raw[..semi].Trim() : raw.Trim();
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    private static string NormalizeAudioCodecs(DashAudioStream audio)
    {
        if (!string.IsNullOrWhiteSpace(audio.Codecs))
            return audio.Codecs.Trim();
        return audio.Kind switch
        {
            AudioTrackKind.DolbyAtmos => "ec-3",
            AudioTrackKind.HiResFlac => "fLaC",
            _ => "mp4a.40.2"
        };
    }

    private static string Escape(string s) => SecurityElement.Escape(s) ?? string.Empty;
}
