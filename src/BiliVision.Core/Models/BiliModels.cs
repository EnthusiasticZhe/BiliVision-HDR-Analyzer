namespace BiliVision.Core.Models;

public sealed record VideoCardItem
{
    public string Bvid { get; init; } = string.Empty;
    public long Aid { get; init; }
    public long Cid { get; init; }
    public string Title { get; init; } = string.Empty;
    public string CoverUrl { get; init; } = string.Empty;
    public string AuthorName { get; init; } = string.Empty;
    public long AuthorMid { get; init; }
    public long DurationSec { get; init; }
    public long ViewCount { get; init; }
    public long DanmakuCount { get; init; }
    public long PubDateSec { get; init; }
    public string? BadgeText { get; init; }
    public bool IsBangumi { get; init; }
    public long? EpId { get; init; }
    public long? SeasonId { get; init; }
}

public sealed record VideoPageItem(long Cid, int PageNumber, string Title, long DurationSec);

public sealed record VideoEpisodeItem(string Bvid, long Aid, long Cid, string Title, string CoverUrl, long DurationSec, long? EpId = null);

public sealed record VideoDetailInfo
{
    public string Bvid { get; init; } = string.Empty;
    public long Aid { get; init; }
    public long Cid { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string CoverUrl { get; init; } = string.Empty;
    public string OwnerName { get; init; } = string.Empty;
    public long OwnerMid { get; init; }
    public string OwnerFace { get; init; } = string.Empty;
    public long ViewCount { get; init; }
    public long DanmakuCount { get; init; }
    public long LikeCount { get; init; }
    public long CoinCount { get; init; }
    public long FavoriteCount { get; init; }
    public long PubDateSec { get; init; }
    public string ZoneName { get; init; } = string.Empty;
    public IReadOnlyList<VideoPageItem> Pages { get; init; } = [];
    public IReadOnlyList<VideoEpisodeItem> SeasonEpisodes { get; init; } = [];
    public string? SeasonTitle { get; init; }
}

public enum AudioTrackKind
{
    Normal = 0,
    DolbyAtmos = 1,
    HiResFlac = 2
}

public static class CdnUrlSorter
{
    /// <summary>
    /// Orders Bilibili DASH URLs so official UPOS CDNs are tried first and unreliable
    /// PCDN / MCDN nodes (e.g. *.mcdn.bilivideo.cn:8082, *.edge.mountaintoys.cn, *.szbdyd.com)
    /// are demoted to last-resort fallbacks while preserving original relative order within each tier.
    /// </summary>
    public static IReadOnlyList<string> Prioritize(string? baseUrl, IReadOnlyList<string>? backupUrls)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<(string Url, int Tier, int Index)>(4);

        void Add(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            string trimmed = url.Trim();
            if (seen.Add(trimmed))
                candidates.Add((trimmed, GetTier(trimmed), candidates.Count));
        }

        Add(baseUrl);
        if (backupUrls is not null)
        {
            foreach (var u in backupUrls) Add(u);
        }

        if (candidates.Count <= 1)
            return candidates.Count == 1 ? [candidates[0].Url] : [];

        candidates.Sort(static (a, b) =>
        {
            int c = a.Tier.CompareTo(b.Tier);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        });

        var result = new string[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
            result[i] = candidates[i].Url;
        return result;
    }

    public static int GetTier(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return 3;

        string host = uri.Host.ToLowerInvariant();
        bool nonStandardPort = !uri.IsDefaultPort && uri.Port is not (80 or 443);

        // Tier 3: Known PCDN / MCDN nodes & high-port residential relays (frequent connection refused / HTTP2 resets)
        if (nonStandardPort ||
            host.Contains(".mcdn.", StringComparison.Ordinal) ||
            host.Contains("pcdn", StringComparison.Ordinal) ||
            host.EndsWith(".szbdyd.com", StringComparison.Ordinal) ||
            host.EndsWith(".mountaintoys.cn", StringComparison.Ordinal) ||
            host.EndsWith(".bilivideo.cn", StringComparison.Ordinal) && host.StartsWith("xy", StringComparison.Ordinal))
        {
            return 3;
        }

        // Tier 0: Official Bilibili UPOS CDN mirrors (fastest, full HTTP Range & HTTP/2 stability)
        if (host.StartsWith("upos-", StringComparison.Ordinal) &&
            (host.EndsWith(".bilivideo.com", StringComparison.Ordinal) ||
             host.EndsWith(".akamaized.net", StringComparison.Ordinal)))
        {
            return 0;
        }

        // Tier 1: Other official Bilibili CDN domains
        if (host.EndsWith(".bilivideo.com", StringComparison.Ordinal) ||
            host.EndsWith(".hdslb.com", StringComparison.Ordinal))
        {
            return 1;
        }

        return 2;
    }
}

public sealed record DashVideoStream
{
    public int Qn { get; init; }
    public int Codecid { get; init; }
    public string BaseUrl { get; init; } = string.Empty;
    public IReadOnlyList<string> BackupUrls { get; init; } = [];
    public string? Codecs { get; init; }
    public string? MimeType { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string? FrameRate { get; init; }
    public long Bandwidth { get; init; }
    public string? InitializationRange { get; init; }
    public string? IndexRange { get; init; }
    public bool IsDolbyVision { get; init; }
    public bool IsHdr { get; init; }

    public IEnumerable<string> AllUrls() => CdnUrlSorter.Prioritize(BaseUrl, BackupUrls);
}

public sealed record DashAudioStream
{
    public int Id { get; init; }
    public AudioTrackKind Kind { get; init; }
    public string BaseUrl { get; init; } = string.Empty;
    public IReadOnlyList<string> BackupUrls { get; init; } = [];
    public string? Codecs { get; init; }
    public string? MimeType { get; init; }
    public long Bandwidth { get; init; }
    public string? InitializationRange { get; init; }
    public string? IndexRange { get; init; }

    public IEnumerable<string> AllUrls() => CdnUrlSorter.Prioritize(BaseUrl, BackupUrls);

    public string DisplayLabel => Id switch
    {
        30250 => "杜比全景声 (EAC-3/Atmos)",
        30251 => "Hi-Res 无损 (FLAC)",
        30280 => "192K 高品质",
        30232 => "132K 标准",
        30216 => "64K 省流",
        _ => Kind switch
        {
            AudioTrackKind.DolbyAtmos => $"杜比全景声 ({Id})",
            AudioTrackKind.HiResFlac => $"Hi-Res 无损 ({Id})",
            _ => $"音频 {Id} ({Bandwidth / 1000} kbps)"
        }
    };
}

public sealed record SupportFormatInfo(int Quality, string Description, string NewDescription, IReadOnlyList<string> Codecs);

public sealed record PlayUrlResult
{
    public int CurrentQuality { get; init; }
    public long DurationMs { get; init; }
    public IReadOnlyList<DashVideoStream> VideoStreams { get; init; } = [];
    public IReadOnlyList<DashAudioStream> AudioStreams { get; init; } = [];
    public IReadOnlyList<string> ProgressiveUrls { get; init; } = [];
    public IReadOnlyList<SupportFormatInfo> SupportFormats { get; init; } = [];
    public bool HasDolbyVision => VideoStreams.Any(v => v.IsDolbyVision);
    public bool HasHdr => VideoStreams.Any(v => v.IsHdr);
}

public sealed record SubtitleTrackInfo(long Id, string Language, string LanguageDoc, string Url);

public sealed record PlayerExtraInfo(long LastPlayTimeMs, long LastPlayCid, IReadOnlyList<SubtitleTrackInfo> Subtitles);

public sealed record DanmakuItem(
    long Id,
    int ProgressMs,
    int Mode,
    int FontSize,
    uint ColorRgb,
    string Content,
    int Weight);

public sealed record UserNavInfo
{
    public bool IsLogin { get; init; }
    public long Mid { get; init; }
    public string Uname { get; init; } = "未登录";
    public string FaceUrl { get; init; } = string.Empty;
    public int Level { get; init; }
    public int VipStatus { get; init; }
    public string VipLabel { get; init; } = string.Empty;
}

public sealed record QrCodeSession(string Url, string QrCodeKey);

public sealed record QrPollResult(int Code, string Message, bool IsSuccess, bool IsExpired, bool IsScanned);

public sealed record LiveRoomItem(long RoomId, string Title, string Uname, string CoverUrl, long Online, string AreaName);

public sealed record LiveQualityOption(int Qn, string Description);

public sealed record LiveStreamInfo(
    long RoomId,
    string PlayUrl,
    int CurrentQn,
    string QualityDescription,
    IReadOnlyList<LiveQualityOption> AvailableQualities);

public sealed record FavFolderItem(long Id, string Title, int MediaCount, string CoverUrl);

public sealed record HistoryItem(
    string Bvid,
    long Aid,
    long Cid,
    string Title,
    string CoverUrl,
    string AuthorName,
    long ViewAtSec,
    long ProgressSec,
    long DurationSec,
    string Business,
    long? EpId,
    long AuthorMid = 0);

public sealed record BangumiFollowItem(
    long SeasonId,
    long? EpId,
    string Title,
    string CoverUrl,
    string NewEpDisplay,
    string ProgressDisplay);

public sealed record DynamicUpItem(long Mid, string Uname, string FaceUrl, bool HasUpdate, bool IsAll = false);

public sealed record BiliZone(int Tid, string Name)
{
    public static readonly List<BiliZone> All = new()
    {
        new(1, "动画"),
        new(13, "番剧"),
        new(167, "国创"),
        new(3, "音乐"),
        new(129, "舞蹈"),
        new(4, "游戏"),
        new(36, "知识"),
        new(188, "科技"),
        new(234, "运动"),
        new(223, "汽车"),
        new(160, "生活"),
        new(211, "美食"),
        new(217, "动物圈"),
        new(119, "鬼畜"),
        new(155, "时尚"),
        new(5, "娱乐"),
        new(181, "影视"),
        new(177, "纪录片")
    };
}

public sealed record CommentItem
{
    public long Rpid { get; init; }
    public long RootId { get; init; }
    public long Mid { get; init; }
    public string AuthorName { get; init; } = string.Empty;
    public string AvatarUrl { get; init; } = string.Empty;
    public int Level { get; init; }
    public string Message { get; init; } = string.Empty;
    public long LikeCount { get; init; }
    public long CtimeSec { get; init; }
    public string TimeDesc { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public bool IsPinned { get; init; }
    public bool UpLiked { get; init; }
    public int SubReplyCount { get; init; }
    public IReadOnlyList<CommentItem> SubReplies { get; init; } = [];
}

public sealed record CommentPageResult(
    IReadOnlyList<CommentItem> Items,
    int TotalCount,
    int NextCursor,
    string? NextOffset,
    bool IsEnd);

public sealed record UpSpaceInfo
{
    public long Mid { get; init; }
    public string Name { get; init; } = string.Empty;
    public string FaceUrl { get; init; } = string.Empty;
    public string Sign { get; init; } = string.Empty;
    public int Level { get; init; }
    public string OfficialTitle { get; init; } = string.Empty;
    public long Followers { get; init; }
    public long Following { get; init; }
    public bool IsFollowed { get; init; }
}

public sealed record UpVideosPageResult(
    IReadOnlyList<VideoCardItem> Items,
    int TotalCount,
    bool HasMore,
    string? NextDynamicOffset = null,
    bool UsedDynamicFallback = false);

public sealed record SearchTrendingItem(
    int Rank,
    string Keyword,
    string ShowName,
    string IconUrl,
    long HeatScore);

public sealed record SearchDefaultWord(
    string ShowName,
    string Keyword);

public sealed record SearchUserItem
{
    public long Mid { get; init; }
    public string Name { get; init; } = string.Empty;
    public string FaceUrl { get; init; } = string.Empty;
    public string Sign { get; init; } = string.Empty;
    public long Fans { get; init; }
    public int Videos { get; init; }
    public int Level { get; init; }
    public string OfficialTitle { get; init; } = string.Empty;
}
