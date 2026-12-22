using System.Text;
using System.Text.Json;
using BiliVision.Core.Auth;
using BiliVision.Core.Danmaku;
using BiliVision.Core.Models;
using BiliVision.Core.Playback;
using BiliVision.Core.Settings;
using Xunit;

namespace BiliVision.Core.Tests;

public class CoreTests
{
    [Fact]
    public void WbiSigner_ProducesExpectedMixinKeyAndSignature()
    {
        // Known Bilibili API docs test vector
        var keys = new WbiKeys(
            ImgKey: "7cd084941338484aae1ad9425b84077c",
            SubKey: "4932caff0ff746eab6f01bf08b70ac45",
            FetchedAtEpochSec: 1702204169);

        string mixin = WbiSigner.GenMixinKey(keys.ImgKey + keys.SubKey);
        Assert.Equal("ea1db124af3c7062474693fa704f4ff8", mixin);

        var signed = WbiSigner.SignQuery(
            new Dictionary<string, string> { ["foo"] = "114", ["bar"] = "514", ["baz"] = "1919810" },
            keys,
            nowEpochSec: 1702204169);

        Assert.Equal("1702204169", signed["wts"]);
        Assert.Equal("6149fdadf571698ca7e6a567265cd0ee", signed["w_rid"]);

        var special = WbiSigner.SignQuery(
            new Dictionary<string, string> { ["q"] = "a!'()* b" },
            keys,
            nowEpochSec: 1702204169);
        Assert.Equal("a!'()* b", special["q"]);
        Assert.Equal(32, special["w_rid"].Length);
    }

    [Fact]
    public void DanmakuProtobufParser_ParsesAndSortsSegments()
    {
        byte[] elemLate = BuildDanmakuElemBytes(id: 200, progressMs: 12500, mode: 1, fontSize: 25, color: 0xFB7299, content: "杜比视界测试");
        byte[] elemEarly = BuildDanmakuElemBytes(id: 100, progressMs: 3200, mode: 5, fontSize: 25, color: 0xFFFFFF, content: "前方高能");

        using var ms = new MemoryStream();
        WriteTag(ms, 1, 2);
        WriteVarint(ms, (ulong)elemLate.Length);
        ms.Write(elemLate);

        WriteTag(ms, 1, 2);
        WriteVarint(ms, (ulong)elemEarly.Length);
        ms.Write(elemEarly);

        var parsed = DanmakuProtobufParser.ParseSegReply(ms.ToArray());
        Assert.Equal(2, parsed.Count);
        Assert.Equal("前方高能", parsed[0].Content);
        Assert.Equal(3200, parsed[0].ProgressMs);
        Assert.Equal(5, parsed[0].Mode);
        Assert.Equal("杜比视界测试", parsed[1].Content);
        Assert.Equal(0xFB7299u, parsed[1].ColorRgb);
    }

    [Fact]
    public void StreamSelector_PrioritizesDolbyVisionAndAtmos()
    {
        var result = new PlayUrlResult
        {
            VideoStreams =
            [
                new DashVideoStream { Qn = 80, Codecid = 7, BaseUrl = "https://cdn/1080avc.m4s", Codecs = "avc1.640032", Bandwidth = 2000000 },
                new DashVideoStream { Qn = 120, Codecid = 12, BaseUrl = "https://cdn/4k.m4s", Codecs = "hev1.1.6.L150", Bandwidth = 8000000 },
                new DashVideoStream { Qn = 125, Codecid = 12, BaseUrl = "https://cdn/hdr.m4s", Codecs = "hev1.2.4.L150", Bandwidth = 10000000, IsHdr = true },
                new DashVideoStream { Qn = 126, Codecid = 12, BaseUrl = "https://cdn/dv.m4s", Codecs = "dvh1.05.06", Bandwidth = 14000000, IsDolbyVision = true, IsHdr = true }
            ],
            AudioStreams =
            [
                new DashAudioStream { Id = 30280, Kind = AudioTrackKind.Normal, BaseUrl = "https://cdn/192k.m4s", Bandwidth = 192000 },
                new DashAudioStream { Id = 30250, Kind = AudioTrackKind.DolbyAtmos, BaseUrl = "https://cdn/atmos.m4s", Bandwidth = 448000 }
            ]
        };

        var settings = new AppSettings
        {
            PreferDolbyVisionAndHdr = true,
            PreferredQn = 126,
            PreferredCodec = VideoCodecPreference.Hevc,
            PreferredAudio = AudioQualityPreference.DolbyAtmos
        };

        var sel = StreamSelector.SelectStreams(result, settings);
        Assert.NotNull(sel.Video);
        Assert.Equal(126, sel.Video!.Qn);
        Assert.True(sel.Video.IsDolbyVision);
        Assert.NotNull(sel.Audio);
        Assert.Equal(30250, sel.Audio!.Id);
    }

    [Fact]
    public void JsonAotContext_RoundTripsSettingsAndPlayResult()
    {
        var original = new AppSettings
        {
            HdrOutputMode = HdrOutputMode.KeepDesktopHdr,
            ToneMappingCurve = "bt.2390",
            PreferDolbyVisionAndHdr = true,
            PreferredCodec = VideoCodecPreference.Av1,
            AudioSpdifPassthrough = true,
            DanmakuStroke = DanmakuStrokeStyle.Outline,
            DanmakuFontFamily = "SimHei",
            DanmakuBold = false,
            SubtitlesEnabledByDefault = false,
            SubtitleFontSize = 52,
            SubtitleColor = "#FFFFE066",
            AutoLaunchVisionMpvForDv = true,
            VisionMpvPath = @"C:\VisionMPV\VisionMPV.exe"
        };

        string json = JsonSerializer.Serialize(original, BiliJsonContext.Default.AppSettings);
        var restored = JsonSerializer.Deserialize(json, BiliJsonContext.Default.AppSettings);
        Assert.NotNull(restored);
        Assert.Equal(HdrOutputMode.KeepDesktopHdr, restored!.HdrOutputMode);
        Assert.Equal("bt.2390", restored.ToneMappingCurve);
        Assert.Equal(VideoCodecPreference.Av1, restored.PreferredCodec);
        Assert.True(restored.AudioSpdifPassthrough);
        Assert.Equal(DanmakuStrokeStyle.Outline, restored.DanmakuStroke);
        Assert.Equal("SimHei", restored.DanmakuFontFamily);
        Assert.False(restored.DanmakuBold);
        Assert.False(restored.SubtitlesEnabledByDefault);
        Assert.Equal(52, restored.SubtitleFontSize);
        Assert.Equal("#FFFFE066", restored.SubtitleColor);
        Assert.True(restored.AutoLaunchVisionMpvForDv);
        Assert.Equal(@"C:\VisionMPV\VisionMPV.exe", restored.VisionMpvPath);
    }

    [Fact]
    public void SettingsStore_AutoHealsSliderClampCorruptedDefaults()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"bilivision_test_{Guid.NewGuid():N}.json");
        try
        {
            var corrupted = new AppSettings
            {
                DanmakuOpacity = 0.20000000298023224,
                DanmakuFontSize = 16,
                DanmakuSpeed = 0.5,
                SubtitleFontSize = 28,
                SubtitlePosition = 60
            };
            File.WriteAllText(tempFile, JsonSerializer.Serialize(corrupted, BiliJsonContext.Default.AppSettings));

            var store = new SettingsStore(tempFile);
            Assert.Equal(0.90, store.Current.DanmakuOpacity, 3);
            Assert.Equal(24, store.Current.DanmakuFontSize);
            Assert.Equal(1.0, store.Current.DanmakuSpeed, 3);
            Assert.Equal(48, store.Current.SubtitleFontSize);
            Assert.Equal(94, store.Current.SubtitlePosition);

            var reloaded = new SettingsStore(tempFile);
            Assert.Equal(0.90, reloaded.Current.DanmakuOpacity, 3);
            Assert.Equal(24, reloaded.Current.DanmakuFontSize);

            // Also test when user later bumped font size to 24 while float32 clamped opacity+speed remained
            var partialCorrupted = new AppSettings
            {
                DanmakuOpacity = 0.20000000298023224,
                DanmakuFontSize = 24,
                DanmakuSpeed = 0.5
            };
            File.WriteAllText(tempFile, JsonSerializer.Serialize(partialCorrupted, BiliJsonContext.Default.AppSettings));
            var healedPartial = new SettingsStore(tempFile);
            Assert.Equal(0.90, healedPartial.Current.DanmakuOpacity, 3);
            Assert.Equal(1.0, healedPartial.Current.DanmakuSpeed, 3);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void FormatUtils_FormatsPubDate()
    {
        Assert.Equal(string.Empty, FormatUtils.FormatPubDate(0));
        Assert.Equal(string.Empty, FormatUtils.FormatPubDate(-1));
        string expected = DateTimeOffset.FromUnixTimeSeconds(1735689600).ToLocalTime().ToString("yyyy-MM-dd");
        Assert.Equal(expected, FormatUtils.FormatPubDate(1735689600));
    }

    [Fact]
    public void FormatUtils_ToThumbnailUrl_ResizesHdslbOnly()
    {
        Assert.Equal(
            "https://i0.hdslb.com/bfs/archive/abc.jpg@640w_360h_1c.jpg",
            FormatUtils.ToThumbnailUrl("https://i0.hdslb.com/bfs/archive/abc.jpg"));
        Assert.Equal(
            "https://i2.hdslb.com/bfs/face/xyz.png@96w_96h_1c.jpg",
            FormatUtils.ToThumbnailUrl("https://i2.hdslb.com/bfs/face/xyz.png", 96, 96));
        Assert.Equal(
            "https://i0.hdslb.com/bfs/archive/abc.jpg@320w_180h.webp",
            FormatUtils.ToThumbnailUrl("https://i0.hdslb.com/bfs/archive/abc.jpg@320w_180h.webp"));
        Assert.Equal(
            "https://i0.hdslb.com/bfs/archive/abc.jpg?token=1",
            FormatUtils.ToThumbnailUrl("https://i0.hdslb.com/bfs/archive/abc.jpg?token=1"));
        Assert.Equal(
            "https://example.com/pic.jpg",
            FormatUtils.ToThumbnailUrl("https://example.com/pic.jpg"));
    }

    [Fact]
    public void SmoothScrollPhysics_ConvergesIndependentlyOfFrameRate()
    {
        var p144 = new SmoothScrollPhysics();
        var p60 = new SmoothScrollPhysics();

        Assert.True(p144.AddWheelDelta(-120, 0, 900, 2000, 1.0));
        Assert.True(p60.AddWheelDelta(-120, 0, 900, 2000, 1.0));
        Assert.Equal(p144.TargetOffset, p60.TargetOffset, 6);

        for (int i = 0; i < 24; i++)
            p144.Step(1.0 / 144.0, 2000);

        for (int i = 0; i < 10; i++)
            p60.Step(1.0 / 60.0, 2000);

        Assert.InRange(Math.Abs(p144.CurrentOffset - p60.CurrentOffset), 0, 1.5);

        for (int i = 0; i < 120 && p144.Step(1.0 / 144.0, 2000); i++) { }
        Assert.False(p144.IsAnimating);
        Assert.Equal(p144.TargetOffset, p144.CurrentOffset, 6);
    }

    [Fact]
    public void SmoothScrollPhysics_ReversesInstantlyAndClamps()
    {
        var physics = new SmoothScrollPhysics();
        Assert.True(physics.AddWheelDelta(-240, 100, 900, 1000, 1.0));
        Assert.True(physics.TargetOffset > 100);

        physics.Step(1.0 / 144.0, 1000);
        double midOffset = physics.CurrentOffset;

        // Reversing wheel direction anchors target from current position and moves upward immediately
        Assert.True(physics.AddWheelDelta(120, midOffset, 900, 1000, 1.05));
        Assert.True(physics.TargetOffset < midOffset);

        // Overshooting top clamps to 0, overshooting bottom clamps to scrollableHeight
        Assert.True(physics.AddWheelDelta(12000, midOffset, 900, 1000, 1.1));
        Assert.Equal(0.0, physics.TargetOffset, 6);
        Assert.True(physics.AddWheelDelta(-12000, midOffset, 900, 1000, 1.2));
        Assert.Equal(1000.0, physics.TargetOffset, 6);

        // Already at bottom -> no animation needed
        physics.SyncFromExternal(1000.0);
        Assert.False(physics.AddWheelDelta(-120, 1000.0, 900, 1000, 2.0));
    }

    [Fact]
    public void SettingsStore_ResetsPersistedPlaybackSpeedToNormal()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"bilivision-settings-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, """{"playbackSpeed": 0.75, "audioSpdifPassthrough": true, "audioExclusive": false}""");
            var store = new SettingsStore(tempPath);

            Assert.Equal(1.0, store.Current.PlaybackSpeed, 6);
            Assert.True(store.Current.AudioSpdifPassthrough);
            Assert.False(store.Current.AudioExclusive);

            // Healed value should also be persisted back to disk
            string persisted = File.ReadAllText(tempPath);
            Assert.DoesNotContain("0.75", persisted);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void SettingsStore_NormalizesAndPersistsUiScalePercent()
    {
        Assert.Equal(100, AppSettings.NormalizeUiScalePercent(80));
        Assert.Equal(100, AppSettings.NormalizeUiScalePercent(100));
        Assert.Equal(125, AppSettings.NormalizeUiScalePercent(125));
        Assert.Equal(150, AppSettings.NormalizeUiScalePercent(150));
        Assert.Equal(175, AppSettings.NormalizeUiScalePercent(200));

        string tempPath = Path.Combine(Path.GetTempPath(), $"bilivision-scale-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, """{"uiScalePercent": 150}""");
            var store = new SettingsStore(tempPath);
            Assert.Equal(150, store.Current.UiScalePercent);

            File.WriteAllText(tempPath, """{"uiScalePercent": 999}""");
            var healed = new SettingsStore(tempPath);
            Assert.Equal(175, healed.Current.UiScalePercent);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void SettingsStore_PerDisplayProfiles_SwitchAndPersistIndependently()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"bilivision-display-profiles-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempPath);

            // 1. Bind 4K TV and configure large couch settings (including danmaku 56px > old 40px limit)
            store.ActivateDisplayProfile("EDID:5262-0001:TCL SMART TV", "TCL SMART TV", out bool tvIsNew);
            Assert.True(tvIsNew);
            store.Current.UiScalePercent = 150;
            store.Current.DanmakuFontSize = 56;
            store.Current.SubtitleFontSize = 64;
            store.Current.HdrOutputMode = HdrOutputMode.KeepDesktopHdr;
            store.Save();

            // 2. Switch to PC monitor and configure compact desktop settings
            store.ActivateDisplayProfile("EDID:1E6D-5B55:LG ULTRAGEAR", "LG ULTRAGEAR", out bool pcIsNew);
            Assert.True(pcIsNew);
            store.Current.UiScalePercent = 100;
            store.Current.DanmakuFontSize = 22;
            store.Current.SubtitleFontSize = 44;
            store.Current.HdrOutputMode = HdrOutputMode.SdrToneMap;
            store.Save();

            // 3. Switch back to TV -> all 4 TV settings automatically restored
            var tvProfile = store.ActivateDisplayProfile("EDID:5262-0001:TCL SMART TV", "TCL SMART TV", out bool tvIsNewAgain);
            Assert.False(tvIsNewAgain);
            Assert.Equal(150, tvProfile.UiScalePercent);
            Assert.Equal(56, tvProfile.DanmakuFontSize);
            Assert.Equal(64, tvProfile.SubtitleFontSize);
            Assert.Equal(HdrOutputMode.KeepDesktopHdr, tvProfile.HdrOutputMode);
            Assert.Equal(56, store.Current.DanmakuFontSize);

            // 4. Reload from disk (Native AOT JSON context round-trip) -> both profiles preserved
            var reloaded = new SettingsStore(tempPath);
            Assert.Equal(2, reloaded.Current.DisplayProfiles.Count);

            var pcProfile = reloaded.ActivateDisplayProfile("EDID:1E6D-5B55:LG ULTRAGEAR", "LG ULTRAGEAR", out bool pcIsNewAgain);
            Assert.False(pcIsNewAgain);
            Assert.Equal(100, pcProfile.UiScalePercent);
            Assert.Equal(22, pcProfile.DanmakuFontSize);
            Assert.Equal(44, pcProfile.SubtitleFontSize);
            Assert.Equal(HdrOutputMode.SdrToneMap, pcProfile.HdrOutputMode);
            Assert.Equal(22, reloaded.Current.DanmakuFontSize);

            // 5. Bounds check for widened danmaku range (14..64)
            Assert.Equal(14, AppSettings.NormalizeDanmakuFontSize(8));
            Assert.Equal(64, AppSettings.NormalizeDanmakuFontSize(80));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void SettingsStore_SearchHistory_DeduplicatesTrimsAndPersists()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"bilivision-search-history-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempPath);
            for (int i = 1; i <= 25; i++)
                store.AddSearchHistory($"词条{i}");

            // Trims to MaxSearchHistoryItems (20), newest first
            Assert.Equal(AppSettings.MaxSearchHistoryItems, store.Current.SearchHistory.Count);
            Assert.Equal("词条25", store.Current.SearchHistory[0]);
            Assert.Equal("词条6", store.Current.SearchHistory[^1]);

            // Deduplicates case-insensitively and bumps to front
            store.AddSearchHistory("黑神话悟空");
            store.AddSearchHistory("4K HDR");
            store.AddSearchHistory("4k hdr");
            Assert.Equal("4k hdr", store.Current.SearchHistory[0]);
            Assert.Equal("黑神话悟空", store.Current.SearchHistory[1]);
            Assert.Equal(1, store.Current.SearchHistory.Count(h => string.Equals(h, "4k hdr", StringComparison.OrdinalIgnoreCase)));

            // Remove single item & reload from disk
            store.RemoveSearchHistory("黑神话悟空");
            var reloaded = new SettingsStore(tempPath);
            Assert.DoesNotContain("黑神话悟空", reloaded.Current.SearchHistory);
            Assert.Equal("4k hdr", reloaded.Current.SearchHistory[0]);

            // Clear all
            reloaded.ClearSearchHistory();
            var reloadedAfterClear = new SettingsStore(tempPath);
            Assert.Empty(reloadedAfterClear.Current.SearchHistory);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void DashManifestBuilder_GeneratesValidMpdWithDolbyVisionSegmentBaseAndCodecs()
    {
        var video = new DashVideoStream
        {
            Qn = 126,
            Codecid = 12,
            BaseUrl = "https://cdn.example.com/v.m4s",
            Codecs = "dvh1.05.06",
            MimeType = "video/mp4",
            Width = 3840,
            Height = 2160,
            FrameRate = "59.94",
            Bandwidth = 18_500_000,
            InitializationRange = "0-1042",
            IndexRange = "1043-4512",
            IsDolbyVision = true,
            IsHdr = true
        };
        var audio = new DashAudioStream
        {
            Id = 30250,
            Kind = AudioTrackKind.DolbyAtmos,
            BaseUrl = "https://cdn.example.com/a.m4s",
            Codecs = "ec-3",
            MimeType = "audio/mp4",
            Bandwidth = 448_000,
            InitializationRange = "0-812",
            IndexRange = "813-2210"
        };

        string mpd = DashManifestBuilder.BuildMpd(
            video,
            audio,
            durationMs: 245_600,
            videoProxyUrl: "http://127.0.0.1:51234/abc/video.m4s?a=1&b=2",
            audioProxyUrl: "http://127.0.0.1:51234/abc/audio.m4s");

        var doc = System.Xml.Linq.XDocument.Parse(mpd);
        Assert.Equal("MPD", doc.Root?.Name.LocalName);
        Assert.Equal("PT245.6S", doc.Root?.Attribute("mediaPresentationDuration")?.Value);
        Assert.Contains("codecs=\"dvh1.05.06\"", mpd);
        Assert.Contains("indexRange=\"1043-4512\"", mpd);
        Assert.Contains("range=\"0-1042\"", mpd);
        Assert.Contains("codecs=\"ec-3\"", mpd);
        Assert.Contains("indexRange=\"813-2210\"", mpd);
        Assert.Contains("a=1&amp;b=2", mpd);
    }

    [Fact]
    public void SidxParser_AndSegmentTemplateMpd_ProduceValidTimelineAndByteRanges()
    {
        // Build a valid version-0 sidx box with 3 entries (2 x 15000 + 1 x 9000 ticks at timescale 2997)
        byte[] buf = new byte[32 + 3 * 12];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0, 4), (uint)buf.Length);
        buf[4] = (byte)'s'; buf[5] = (byte)'i'; buf[6] = (byte)'d'; buf[7] = (byte)'x';
        buf[8] = 0; // version 0
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(12, 4), 1);    // ref_id
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(16, 4), 2997); // timescale
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(20, 4), 0);    // earliest_pts
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(24, 4), 0);    // first_offset
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(30, 2), 3);    // ref_count
        uint[] sizes = [1000, 2000, 500];
        uint[] durs = [15000, 15000, 9000];
        for (int i = 0; i < 3; i++)
        {
            int off = 32 + i * 12;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(off, 4), sizes[i]);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(off + 4, 4), durs[i]);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(off + 8, 4), 0x9000_0000u);
        }

        var table = SidxParser.Parse(buf, sidxEndByteInclusive: 1509);
        Assert.NotNull(table);
        Assert.Equal(2997u, table!.Timescale);
        Assert.Equal(3, table.Segments.Count);
        Assert.Equal(1510, table.Segments[0].StartByte);
        Assert.Equal(2509, table.Segments[0].EndByte);
        Assert.Equal(2510, table.Segments[1].StartByte);
        Assert.Equal(4509, table.Segments[1].EndByte);
        Assert.Equal(4510, table.Segments[2].StartByte);
        Assert.Equal(5009, table.Segments[2].EndByte);

        var video = new DashVideoStream
        {
            Qn = 126, Codecid = 12, BaseUrl = "https://cdn/v.m4s", Codecs = "hvc1.2.4.H150.90",
            MimeType = "video/mp4", Width = 3840, Height = 2160, Bandwidth = 18_000_000, IsDolbyVision = true
        };
        string mpd = DashManifestBuilder.BuildSegmentTemplateMpd(
            video, table, "http://127.0.0.1:9999/id/v/init.mp4", "http://127.0.0.1:9999/id/v/seg_$Number$.m4s",
            audio: null, audioSidx: null, audioInitUrl: null, audioMediaTemplateUrl: null, durationMs: 13_013);
        var doc = System.Xml.Linq.XDocument.Parse(mpd);
        Assert.Equal("MPD", doc.Root?.Name.LocalName);
        Assert.Contains("profiles=\"urn:mpeg:dash:profile:isoff-live:2011\"", mpd);
        Assert.Contains("<S t=\"0\" d=\"15000\" r=\"1\" />", mpd);
        Assert.Contains("<S d=\"9000\" />", mpd);
    }

    [Fact]
    public void CdnUrlSorter_PrioritizesUposAndDemotesMcdnPcdn()
    {
        string mcdn = "https://xy115x231x41x12xy.mcdn.bilivideo.cn:8082/v1/resource/upgcxcode/a-30280.m4s";
        string mountain = "https://tbf598o.edge.mountaintoys.cn/upgcxcode/a-30280.m4s";
        string cnEdge = "https://cn-lnsy-cu-01-01.bilivideo.com/upgcxcode/a-30280.m4s";
        string uposHw = "https://upos-sz-mirrorhw.bilivideo.com/upgcxcode/a-30280.m4s";
        string uposCos = "https://upos-sz-mirrorcos.bilivideo.com/upgcxcode/a-30280.m4s";

        var sorted = CdnUrlSorter.Prioritize(mcdn, [mountain, cnEdge, uposHw, uposCos, mcdn]);
        Assert.Equal(5, sorted.Count);
        Assert.Equal(uposHw, sorted[0]);
        Assert.Equal(uposCos, sorted[1]);
        Assert.Equal(cnEdge, sorted[2]);
        Assert.Equal(mcdn, sorted[3]);
        Assert.Equal(mountain, sorted[4]);
    }

    [Fact]
    public void DolbyVisionMetadataParser_ParsesDvvCBoxAndConvertsPqToNits()
    {
        // Construct a 32-byte dvvC box embedded in a mock moov payload:
        // version=1.0, profile=8, level=6, rpu=1, el=0, bl=1, bl_signal_compat=1 (Profile 8.1)
        byte[] moov = new byte[48];
        int off = 10;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(off, 4), 32);
        moov[off + 4] = (byte)'d'; moov[off + 5] = (byte)'v'; moov[off + 6] = (byte)'v'; moov[off + 7] = (byte)'C';
        moov[off + 8] = 1; // major
        moov[off + 9] = 0; // minor
        ushort flags = (ushort)((8 << 9) | (6 << 3) | (1 << 2) | (0 << 1) | 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(moov.AsSpan(off + 10, 2), flags);
        moov[off + 12] = 0x10; // bl_signal_compatibility_id = 1

        var cfg = DolbyVisionMetadataParser.ParseFromInitBytes(moov);
        Assert.NotNull(cfg);
        Assert.Equal("dvvC", cfg!.BoxType);
        Assert.Equal(1, cfg.VersionMajor);
        Assert.Equal(0, cfg.VersionMinor);
        Assert.Equal(8, cfg.Profile);
        Assert.Equal(6, cfg.Level);
        Assert.True(cfg.RpuPresent);
        Assert.False(cfg.ElPresent);
        Assert.True(cfg.BlPresent);
        Assert.Equal(1, cfg.BlSignalCompatibilityId);
        Assert.Contains("Profile 8.1", cfg.ProfileLabel);

        // ST.2084 PQ EOTF reference points
        Assert.InRange(DolbyVisionMetadataParser.PqCodeToNits(0.508078), 99.0, 101.0);
        Assert.InRange(DolbyVisionMetadataParser.PqCodeToNits(0.751827), 995.0, 1005.0);
        Assert.Equal(0.0, DolbyVisionMetadataParser.PqCodeToNits(0.0));
    }

    [Fact]
    public void SettingsStore_PersistsWindowsMfModeAndPeakOverridePerDisplay()
    {
        Assert.Equal(0, AppSettings.NormalizeHdrTargetPeakOverride(-100));
        Assert.Equal(0, AppSettings.NormalizeHdrTargetPeakOverride(0));
        Assert.Equal(1000, AppSettings.NormalizeHdrTargetPeakOverride(1000));
        Assert.Equal(2000, AppSettings.NormalizeHdrTargetPeakOverride(2147));
        Assert.Equal(3000, AppSettings.NormalizeHdrTargetPeakOverride(3000));
        Assert.Equal(4000, AppSettings.NormalizeHdrTargetPeakOverride(5000));

        string tempPath = Path.Combine(Path.GetTempPath(), $"bilivision-dv-peak-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempPath);
            store.ActivateDisplayProfile("EDID:EC51-9655:TCL SMART TV", "TCL SMART TV", out _);
            store.Current.HdrOutputMode = HdrOutputMode.WindowsMediaFoundationDv;
            store.Current.HdrTargetPeakOverride = 3000;
            store.Save();

            store.ActivateDisplayProfile("EDID:PC-MON:P27QBC-RG", "P27QBC-RG", out _);
            store.Current.HdrOutputMode = HdrOutputMode.DolbyVisionTvLed;
            store.Current.HdrTargetPeakOverride = 0;
            store.Save();

            var reloaded = new SettingsStore(tempPath);
            var tv = reloaded.ActivateDisplayProfile("EDID:EC51-9655:TCL SMART TV", "TCL SMART TV", out bool isNew);
            Assert.False(isNew);
            Assert.Equal(HdrOutputMode.WindowsMediaFoundationDv, tv.HdrOutputMode);
            Assert.Equal(3000, tv.HdrTargetPeakOverride);
            Assert.Equal(3000, reloaded.Current.HdrTargetPeakOverride);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static byte[] BuildDanmakuElemBytes(long id, int progressMs, int mode, int fontSize, uint color, string content)
    {
        using var ms = new MemoryStream();
        WriteTag(ms, 1, 0); WriteVarint(ms, (ulong)id);
        WriteTag(ms, 2, 0); WriteVarint(ms, (ulong)progressMs);
        WriteTag(ms, 3, 0); WriteVarint(ms, (ulong)mode);
        WriteTag(ms, 4, 0); WriteVarint(ms, (ulong)fontSize);
        WriteTag(ms, 5, 0); WriteVarint(ms, color);
        byte[] utf8 = Encoding.UTF8.GetBytes(content);
        WriteTag(ms, 7, 2); WriteVarint(ms, (ulong)utf8.Length); ms.Write(utf8);
        return ms.ToArray();
    }

    private static void WriteTag(Stream s, int field, int wireType) => WriteVarint(s, (ulong)((field << 3) | wireType));

    private static void WriteVarint(Stream s, ulong v)
    {
        while (v >= 0x80)
        {
            s.WriteByte((byte)((v & 0x7F) | 0x80));
            v >>= 7;
        }
        s.WriteByte((byte)v);
    }
}
