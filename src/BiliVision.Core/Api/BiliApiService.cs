using System.Text.Json;
using System.Text.RegularExpressions;
using BiliVision.Core.Danmaku;
using BiliVision.Core.Models;

namespace BiliVision.Core.Api;

public sealed partial class BiliApiService
{
    // DASH | HDR | 4K | Dolby Audio | Dolby Vision | 8K | AV1
    public const int FullPlayFnval = 16 | 64 | 128 | 256 | 512 | 1024 | 2048; // 4048

    private readonly BiliClient _client;

    public BiliApiService(BiliClient client)
    {
        _client = client;
    }

    public bool IsLoggedIn => _client.Cookies.HasLoginSession;
    public long? CurrentMid => _client.Cookies.Mid;

    public void Logout() => _client.Cookies.ClearLoginCookies();

    // -------------------------------------------------------------------------
    // Auth & User
    // -------------------------------------------------------------------------

    public async Task<UserNavInfo> GetNavUserAsync(CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        using var doc = await _client.GetJsonAsync("https://api.bilibili.com/x/web-interface/nav", includeCookies: true, ct: ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("data", out var data))
            return new UserNavInfo();

        bool isLogin = data.GetBooleanOrDefault("isLogin");
        if (!isLogin) return new UserNavInfo { IsLogin = false };

        long mid = data.GetInt64OrDefault("mid");
        string uname = data.GetStringOrNull("uname") ?? "Bilibili 用户";
        string face = NormalizeImageUrl(data.GetStringOrNull("face"));
        int level = data.TryGetProperty("level_info", out var lvl) ? lvl.GetInt32OrDefault("current_level") : 0;
        int vipStatus = data.GetInt32OrDefault("vipStatus");
        string vipLabel = data.TryGetProperty("vip_label", out var vl) ? (vl.GetStringOrNull("text") ?? string.Empty) : string.Empty;

        return new UserNavInfo
        {
            IsLogin = true,
            Mid = mid,
            Uname = uname,
            FaceUrl = face,
            Level = level,
            VipStatus = vipStatus,
            VipLabel = vipLabel
        };
    }

    public async Task<QrCodeSession> GenerateQrCodeAsync(CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        using var doc = await _client.GetJsonAsync(
            "https://passport.bilibili.com/x/passport-login/web/qrcode/generate",
            includeCookies: true,
            origin: "https://passport.bilibili.com",
            ct: ct).ConfigureAwait(false);
        var data = doc.RootElement.GetProperty("data");
        return new QrCodeSession(
            data.GetStringOrNull("url") ?? string.Empty,
            data.GetStringOrNull("qrcode_key") ?? string.Empty);
    }

    public async Task<QrPollResult> PollQrCodeAsync(string qrcodeKey, CancellationToken ct = default)
    {
        string url = BiliClient.WithQuery(
            "https://passport.bilibili.com/x/passport-login/web/qrcode/poll",
            new Dictionary<string, string> { ["qrcode_key"] = qrcodeKey });

        using var doc = await _client.GetJsonAsync(url, includeCookies: true, origin: "https://passport.bilibili.com", ct: ct).ConfigureAwait(false);
        var data = doc.RootElement.GetProperty("data");
        int code = data.GetInt32OrDefault("code", -1);
        string msg = data.GetStringOrNull("message") ?? string.Empty;

        return new QrPollResult(
            Code: code,
            Message: msg,
            IsSuccess: code == 0,
            IsExpired: code == 86038,
            IsScanned: code == 86090);
    }

    // -------------------------------------------------------------------------
    // Feeds, Categories, Search, Live
    // -------------------------------------------------------------------------

    public async Task<List<VideoCardItem>> GetRecommendAsync(int freshIdx = 1, int ps = 20, CancellationToken ct = default)
    {
        using var doc = await _client.GetWbiJsonAsync(
            "/x/web-interface/wbi/index/top/feed/rcmd",
            new Dictionary<string, string>
            {
                ["ps"] = ps.ToString(),
                ["fresh_idx"] = freshIdx.ToString(),
                ["fresh_idx_1h"] = freshIdx.ToString(),
                ["fetch_row"] = ((freshIdx - 1) * 5 + 1).ToString(),
                ["feed_version"] = "V8"
            },
            ct: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("item", out var items) ||
            items.ValueKind != JsonValueKind.Array)
            return [];

        return ParseVideoCardArray(items);
    }

    public async Task<List<VideoCardItem>> GetPopularAsync(int pn = 1, int ps = 20, CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        string url = BiliClient.WithQuery(
            "https://api.bilibili.com/x/web-interface/popular",
            new Dictionary<string, string> { ["pn"] = pn.ToString(), ["ps"] = ps.ToString() });
        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("list", out var list) ||
            list.ValueKind != JsonValueKind.Array)
            return [];

        return ParseVideoCardArray(list);
    }

    public async Task<List<VideoCardItem>> GetRegionVideosAsync(int rid, int pn = 1, int ps = 24, CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);

        if (pn == 1)
        {
            try
            {
                using var rankDoc = await _client.GetWbiJsonAsync(
                    "/x/web-interface/ranking/v2",
                    new Dictionary<string, string>
                    {
                        ["rid"] = rid.ToString(),
                        ["type"] = "all"
                    },
                    ct: ct).ConfigureAwait(false);

                if (rankDoc.RootElement.TryGetProperty("data", out var rankData) &&
                    rankData.TryGetProperty("list", out var rankList) &&
                    rankList.ValueKind == JsonValueKind.Array)
                {
                    var items = ParseVideoCardArray(rankList);
                    if (items.Count > 0) return items;
                }
            }
            catch
            {
                // Fallback to newlist below if ranking fails for a specific rid.
            }
        }

        string url = BiliClient.WithQuery(
            "https://api.bilibili.com/x/web-interface/newlist",
            new Dictionary<string, string>
            {
                ["rid"] = rid.ToString(),
                ["pn"] = pn.ToString(),
                ["ps"] = ps.ToString()
            });

        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("archives", out var archives) &&
            archives.ValueKind == JsonValueKind.Array)
        {
            return ParseVideoCardArray(archives);
        }
        return [];
    }

    public async Task<List<DynamicUpItem>> GetDynamicPortalUpsAsync(CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        using var doc = await _client.GetJsonAsync(
            "https://api.bilibili.com/x/polymer/web-dynamic/v1/portal",
            ct: ct).ConfigureAwait(false);

        var ups = new List<DynamicUpItem>();
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("up_list", out var list) &&
            list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                long mid = item.GetInt64OrDefault("mid");
                if (mid <= 0) continue;
                ups.Add(new DynamicUpItem(
                    Mid: mid,
                    Uname: item.GetStringOrNull("uname") ?? $"UP {mid}",
                    FaceUrl: NormalizeImageUrl(item.GetStringOrNull("face")),
                    HasUpdate: item.GetBooleanOrDefault("has_update")));
            }
        }
        return ups;
    }

    public async Task<(List<VideoCardItem> Items, string? NextOffset, bool HasMore)> GetDynamicVideosAsync(
        string? offset = null,
        long? hostMid = null,
        CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        var query = new Dictionary<string, string> { ["type"] = "video" };
        if (!string.IsNullOrWhiteSpace(offset))
            query["offset"] = offset;
        if (hostMid is > 0)
            query["host_mid"] = hostMid.Value.ToString();

        string url = BiliClient.WithQuery("https://api.bilibili.com/x/polymer/web-dynamic/v1/feed/all", query);
        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("data", out var data))
            return ([], null, false);

        string? nextOffset = data.GetStringOrNull("offset");
        bool hasMore = data.GetBooleanOrDefault("has_more");
        var list = new List<VideoCardItem>();

        if (data.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("modules", out var mods)) continue;
                string author = string.Empty;
                long authorMid = 0;
                if (mods.TryGetProperty("module_author", out var ma))
                {
                    author = ma.GetStringOrNull("name") ?? string.Empty;
                    authorMid = ma.GetInt64OrDefault("mid");
                }
                if (!mods.TryGetProperty("module_dynamic", out var md) ||
                    !md.TryGetProperty("major", out var major) ||
                    !major.TryGetProperty("archive", out var arc))
                    continue;

                string bvid = arc.GetStringOrNull("bvid") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(bvid)) continue;

                long aid = arc.GetInt64OrDefault("aid");
                string title = arc.GetStringOrNull("title") ?? string.Empty;
                string cover = NormalizeImageUrl(arc.GetStringOrNull("cover"));
                long dur = ParseDurationString(arc.GetStringOrNull("duration_text"));
                long play = 0;
                long danmaku = 0;
                if (arc.TryGetProperty("stat", out var stat))
                {
                    play = ParseCountText(stat.GetStringOrNull("play"));
                    danmaku = ParseCountText(stat.GetStringOrNull("danmaku"));
                }

                list.Add(new VideoCardItem
                {
                    Bvid = bvid,
                    Aid = aid,
                    Title = title,
                    CoverUrl = cover,
                    AuthorName = author,
                    AuthorMid = authorMid,
                    DurationSec = dur,
                    ViewCount = play,
                    DanmakuCount = danmaku
                });
            }
        }
        return (list, nextOffset, hasMore);
    }

    public async Task<List<string>> GetHotSearchAsync(CancellationToken ct = default)
    {
        var trending = await GetSearchTrendingAsync(15, ct).ConfigureAwait(false);
        return trending.Select(t => t.ShowName).ToList();
    }

    public async Task<List<SearchTrendingItem>> GetSearchTrendingAsync(int limit = 16, CancellationToken ct = default)
    {
        var list = new List<SearchTrendingItem>();
        try
        {
            string url = BiliClient.WithQuery(
                "https://api.bilibili.com/x/web-interface/search/square",
                new Dictionary<string, string> { ["limit"] = Math.Clamp(limit, 5, 30).ToString() });
            using var doc = await _client.GetJsonAsync(url, includeCookies: false, ct: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.TryGetProperty("trending", out var trending) &&
                trending.TryGetProperty("list", out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                int rank = 1;
                foreach (var item in arr.EnumerateArray())
                {
                    string kw = item.GetStringOrNull("keyword") ?? string.Empty;
                    string show = item.GetStringOrNull("show_name") ?? kw;
                    if (string.IsNullOrWhiteSpace(kw) && string.IsNullOrWhiteSpace(show)) continue;
                    if (string.IsNullOrWhiteSpace(kw)) kw = show;
                    list.Add(new SearchTrendingItem(
                        Rank: rank++,
                        Keyword: kw,
                        ShowName: show,
                        IconUrl: NormalizeImageUrl(item.GetStringOrNull("icon")),
                        HeatScore: item.GetInt64OrDefault("heat_score")));
                }
            }
        }
        catch
        {
            // Fallback to legacy hotword endpoint
        }

        if (list.Count == 0)
        {
            using var doc = await _client.GetJsonAsync("https://s.search.bilibili.com/main/hotword", includeCookies: false, ct: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("list", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                int rank = 1;
                foreach (var item in arr.EnumerateArray())
                {
                    string kw = item.GetStringOrNull("keyword") ?? string.Empty;
                    string show = item.GetStringOrNull("show_name") ?? kw;
                    if (string.IsNullOrWhiteSpace(kw) && string.IsNullOrWhiteSpace(show)) continue;
                    if (string.IsNullOrWhiteSpace(kw)) kw = show;
                    list.Add(new SearchTrendingItem(
                        Rank: rank++,
                        Keyword: kw,
                        ShowName: show,
                        IconUrl: NormalizeImageUrl(item.GetStringOrNull("icon")),
                        HeatScore: item.GetInt64OrDefault("heat_score")));
                    if (list.Count >= limit) break;
                }
            }
        }

        return list;
    }

    public async Task<SearchDefaultWord?> GetSearchDefaultWordAsync(CancellationToken ct = default)
    {
        try
        {
            using var doc = await _client.GetJsonAsync(
                "https://api.bilibili.com/x/web-interface/search/default",
                includeCookies: false,
                ct: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                string show = data.GetStringOrNull("show_name") ?? string.Empty;
                string kw = data.GetStringOrNull("name") ?? show;
                if (!string.IsNullOrWhiteSpace(show) || !string.IsNullOrWhiteSpace(kw))
                    return new SearchDefaultWord(string.IsNullOrWhiteSpace(show) ? kw : show, string.IsNullOrWhiteSpace(kw) ? show : kw);
            }
        }
        catch
        {
            // Optional UX enhancement; ignore errors.
        }
        return null;
    }

    public async Task<List<string>> GetSearchSuggestionsAsync(string term, CancellationToken ct = default)
    {
        string trimmed = term?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed)) return [];

        string url = BiliClient.WithQuery(
            "https://s.search.bilibili.com/main/suggest",
            new Dictionary<string, string>
            {
                ["term"] = trimmed,
                ["main_ver"] = "v1"
            });

        using var doc = await _client.GetJsonAsync(url, includeCookies: false, ct: ct).ConfigureAwait(false);
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (doc.RootElement.TryGetProperty("result", out var result) &&
            result.TryGetProperty("tag", out var tags) &&
            tags.ValueKind == JsonValueKind.Array)
        {
            foreach (var tag in tags.EnumerateArray())
            {
                string raw = tag.GetStringOrNull("value")
                    ?? tag.GetStringOrNull("term")
                    ?? tag.GetStringOrNull("name")
                    ?? string.Empty;
                string clean = System.Net.WebUtility.HtmlDecode(HtmlTagRegex().Replace(raw, string.Empty)).Trim();
                if (!string.IsNullOrWhiteSpace(clean) && seen.Add(clean))
                    list.Add(clean);
            }
        }
        return list;
    }

    public async Task<List<SearchUserItem>> SearchUsersAsync(
        string keyword,
        int page = 1,
        CancellationToken ct = default)
    {
        using var doc = await _client.GetWbiJsonAsync(
            "/x/web-interface/wbi/search/type",
            new Dictionary<string, string>
            {
                ["search_type"] = "bili_user",
                ["keyword"] = keyword,
                ["page"] = page.ToString(),
                ["page_size"] = "20"
            },
            ct: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("result", out var results) ||
            results.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<SearchUserItem>();
        foreach (var item in results.EnumerateArray())
        {
            long mid = item.GetInt64OrDefault("mid");
            if (mid <= 0) continue;
            string rawName = item.GetStringOrNull("uname") ?? string.Empty;
            string cleanName = System.Net.WebUtility.HtmlDecode(HtmlTagRegex().Replace(rawName, string.Empty)).Trim();
            string official = string.Empty;
            if (item.TryGetProperty("official_verify", out var ov) && ov.ValueKind == JsonValueKind.Object)
                official = ov.GetStringOrNull("desc") ?? string.Empty;

            list.Add(new SearchUserItem
            {
                Mid = mid,
                Name = cleanName,
                FaceUrl = NormalizeImageUrl(item.GetStringOrNull("upic")),
                Sign = item.GetStringOrNull("usign") ?? string.Empty,
                Fans = item.GetInt64OrDefault("fans"),
                Videos = item.GetInt32OrDefault("videos"),
                Level = item.GetInt32OrDefault("level"),
                OfficialTitle = official
            });
        }
        return list;
    }

    public async Task<List<VideoCardItem>> SearchVideosAsync(
        string keyword,
        int page = 1,
        string order = "totalrank",
        CancellationToken ct = default)
    {
        using var doc = await _client.GetWbiJsonAsync(
            "/x/web-interface/wbi/search/type",
            new Dictionary<string, string>
            {
                ["search_type"] = "video",
                ["keyword"] = keyword,
                ["page"] = page.ToString(),
                ["page_size"] = "24",
                ["order"] = order
            },
            ct: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("result", out var results) ||
            results.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<VideoCardItem>();
        foreach (var item in results.EnumerateArray())
        {
            string bvid = item.GetStringOrNull("bvid") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(bvid)) continue;
            string rawTitle = item.GetStringOrNull("title") ?? string.Empty;
            string cleanTitle = HtmlTagRegex().Replace(rawTitle, string.Empty);

            long pubDate = item.GetInt64OrDefault("pubdate");
            if (pubDate <= 0)
                pubDate = item.GetInt64OrDefault("senddate");

            list.Add(new VideoCardItem
            {
                Bvid = bvid,
                Aid = item.GetInt64OrDefault("aid"),
                Title = System.Net.WebUtility.HtmlDecode(cleanTitle),
                CoverUrl = NormalizeImageUrl(item.GetStringOrNull("pic")),
                AuthorName = item.GetStringOrNull("author") ?? string.Empty,
                AuthorMid = item.GetInt64OrDefault("mid"),
                DurationSec = ParseDurationString(item.GetStringOrNull("duration")),
                ViewCount = item.GetInt64OrDefault("play"),
                DanmakuCount = item.GetInt64OrDefault("video_review"),
                PubDateSec = pubDate
            });
        }
        return list;
    }

    public async Task<List<LiveRoomItem>> GetLiveRecommendAsync(int page = 1, CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        string url = BiliClient.WithQuery(
            "https://api.live.bilibili.com/xlive/web-interface/v1/second/getListByArea",
            new Dictionary<string, string>
            {
                ["platform"] = "web",
                ["parent_area_id"] = "0",
                ["area_id"] = "0",
                ["sort_type"] = "online",
                ["page"] = page.ToString()
            });

        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        var list = new List<LiveRoomItem>();
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("list", out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                long roomId = item.GetInt64OrDefault("roomid");
                if (roomId <= 0) continue;
                list.Add(new LiveRoomItem(
                    RoomId: roomId,
                    Title: item.GetStringOrNull("title") ?? string.Empty,
                    Uname: item.GetStringOrNull("uname") ?? string.Empty,
                    CoverUrl: NormalizeImageUrl(item.GetStringOrNull("cover") ?? item.GetStringOrNull("user_cover")),
                    Online: item.GetInt64OrDefault("online"),
                    AreaName: item.GetStringOrNull("area_name") ?? string.Empty));
            }
        }
        return list;
    }

    public async Task<LiveStreamInfo> GetLivePlayUrlAsync(long roomId, int qn = 10000, CancellationToken ct = default)
    {
        string url = BiliClient.WithQuery(
            "https://api.live.bilibili.com/xlive/web-room/v2/index/getRoomPlayInfo",
            new Dictionary<string, string>
            {
                ["room_id"] = roomId.ToString(),
                ["protocol"] = "0,1",
                ["format"] = "0,1,2",
                ["codec"] = "0,1",
                ["qn"] = qn.ToString(),
                ["platform"] = "web",
                ["ptype"] = "8"
            });

        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        var playurl = doc.RootElement.GetProperty("data").GetProperty("playurl_info").GetProperty("playurl");

        var qualities = new List<LiveQualityOption>();
        if (playurl.TryGetProperty("g_qn_desc", out var qnDesc) && qnDesc.ValueKind == JsonValueKind.Array)
        {
            foreach (var q in qnDesc.EnumerateArray())
            {
                qualities.Add(new LiveQualityOption(
                    q.GetInt32OrDefault("qn"),
                    q.GetStringOrNull("desc") ?? string.Empty));
            }
        }

        string bestUrl = string.Empty;
        int currentQn = qn;
        if (playurl.TryGetProperty("stream", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            // Prefer http_hls / fmp4 or http_flv
            foreach (var s in streams.EnumerateArray())
            {
                if (!s.TryGetProperty("format", out var formats) || formats.ValueKind != JsonValueKind.Array) continue;
                foreach (var fmt in formats.EnumerateArray())
                {
                    if (!fmt.TryGetProperty("codec", out var codecs) || codecs.ValueKind != JsonValueKind.Array) continue;
                    foreach (var c in codecs.EnumerateArray())
                    {
                        currentQn = c.GetInt32OrDefault("current_qn", currentQn);
                        string baseUrl = c.GetStringOrNull("base_url") ?? string.Empty;
                        if (c.TryGetProperty("url_info", out var urlInfos) && urlInfos.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var ui in urlInfos.EnumerateArray())
                            {
                                string host = ui.GetStringOrNull("host") ?? string.Empty;
                                string extra = ui.GetStringOrNull("extra") ?? string.Empty;
                                if (!string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(baseUrl))
                                {
                                    bestUrl = host + baseUrl + extra;
                                    break;
                                }
                            }
                        }
                        if (!string.IsNullOrEmpty(bestUrl)) break;
                    }
                    if (!string.IsNullOrEmpty(bestUrl)) break;
                }
                if (!string.IsNullOrEmpty(bestUrl)) break;
            }
        }

        string qDesc = qualities.FirstOrDefault(q => q.Qn == currentQn)?.Description ?? "原画";
        return new LiveStreamInfo(roomId, bestUrl, currentQn, qDesc, qualities);
    }

    // -------------------------------------------------------------------------
    // Personal Library: History, ToView, Favorites, Bangumi
    // -------------------------------------------------------------------------

    public async Task<(List<HistoryItem> Items, long NextMax, long NextViewAt)> GetHistoryAsync(
        long max = 0,
        long viewAt = 0,
        CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        var query = new Dictionary<string, string>
        {
            ["ps"] = "24",
            ["type"] = "archive"
        };
        if (max > 0) query["max"] = max.ToString();
        if (viewAt > 0) query["view_at"] = viewAt.ToString();

        string url = BiliClient.WithQuery("https://api.bilibili.com/x/web-interface/history/cursor", query);
        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        var data = doc.RootElement.GetProperty("data");

        long nextMax = 0, nextViewAt = 0;
        if (data.TryGetProperty("cursor", out var cur))
        {
            nextMax = cur.GetInt64OrDefault("max");
            nextViewAt = cur.GetInt64OrDefault("view_at");
        }

        var list = new List<HistoryItem>();
        if (data.TryGetProperty("list", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (!item.TryGetProperty("history", out var h)) continue;
                string bvid = h.GetStringOrNull("bvid") ?? string.Empty;
                long aid = h.GetInt64OrDefault("oid");
                long cid = h.GetInt64OrDefault("cid");
                long epId = h.GetInt64OrDefault("epid");
                if (string.IsNullOrWhiteSpace(bvid) && aid <= 0) continue;

                list.Add(new HistoryItem(
                    Bvid: bvid,
                    Aid: aid,
                    Cid: cid,
                    Title: item.GetStringOrNull("title") ?? string.Empty,
                    CoverUrl: NormalizeImageUrl(item.GetStringOrNull("cover")),
                    AuthorName: item.GetStringOrNull("author_name") ?? string.Empty,
                    ViewAtSec: item.GetInt64OrDefault("view_at"),
                    ProgressSec: item.GetInt64OrDefault("progress"),
                    DurationSec: item.GetInt64OrDefault("duration"),
                    Business: h.GetStringOrNull("business") ?? "archive",
                    EpId: epId > 0 ? epId : null,
                    AuthorMid: item.GetInt64OrDefault("author_mid")));
            }
        }
        return (list, nextMax, nextViewAt);
    }

    public async Task<List<VideoCardItem>> GetToViewAsync(CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        using var doc = await _client.GetJsonAsync("https://api.bilibili.com/x/v2/history/toview", ct: ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("list", out var arr) ||
            arr.ValueKind != JsonValueKind.Array)
            return [];
        return ParseVideoCardArray(arr);
    }

    public async Task<List<FavFolderItem>> GetFavFoldersAsync(long mid, CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        string url = BiliClient.WithQuery(
            "https://api.bilibili.com/x/v3/fav/folder/created/list-all",
            new Dictionary<string, string> { ["up_mid"] = mid.ToString() });
        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        var list = new List<FavFolderItem>();
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("list", out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                list.Add(new FavFolderItem(
                    Id: item.GetInt64OrDefault("id"),
                    Title: item.GetStringOrNull("title") ?? string.Empty,
                    MediaCount: item.GetInt32OrDefault("media_count"),
                    CoverUrl: NormalizeImageUrl(item.GetStringOrNull("cover"))));
            }
        }
        return list;
    }

    public async Task<List<VideoCardItem>> GetFavFolderMediaAsync(long mediaId, int pn = 1, CancellationToken ct = default)
    {
        string url = BiliClient.WithQuery(
            "https://api.bilibili.com/x/v3/fav/resource/list",
            new Dictionary<string, string>
            {
                ["media_id"] = mediaId.ToString(),
                ["pn"] = pn.ToString(),
                ["ps"] = "20",
                ["platform"] = "web"
            });
        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        var list = new List<VideoCardItem>();
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("medias", out var medias) &&
            medias.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in medias.EnumerateArray())
            {
                string bvid = item.GetStringOrNull("bvid") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(bvid)) continue;
                string upperName = item.TryGetProperty("upper", out var up) ? (up.GetStringOrNull("name") ?? string.Empty) : string.Empty;
                long upperMid = item.TryGetProperty("upper", out var up2) ? up2.GetInt64OrDefault("mid") : 0;
                long play = item.TryGetProperty("cnt_info", out var cnt) ? cnt.GetInt64OrDefault("play") : 0;
                long dm = item.TryGetProperty("cnt_info", out var cnt2) ? cnt2.GetInt64OrDefault("danmaku") : 0;

                list.Add(new VideoCardItem
                {
                    Bvid = bvid,
                    Aid = item.GetInt64OrDefault("id"),
                    Title = item.GetStringOrNull("title") ?? string.Empty,
                    CoverUrl = NormalizeImageUrl(item.GetStringOrNull("cover")),
                    AuthorName = upperName,
                    AuthorMid = upperMid,
                    DurationSec = item.GetInt64OrDefault("duration"),
                    ViewCount = play,
                    DanmakuCount = dm
                });
            }
        }
        return list;
    }

    public async Task<List<BangumiFollowItem>> GetBangumiFollowAsync(long mid, int pn = 1, CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        string url = BiliClient.WithQuery(
            "https://api.bilibili.com/x/space/bangumi/follow/list",
            new Dictionary<string, string>
            {
                ["vmid"] = mid.ToString(),
                ["type"] = "1",
                ["pn"] = pn.ToString(),
                ["ps"] = "24"
            });
        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        var list = new List<BangumiFollowItem>();
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("list", out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                long? epId = item.TryGetProperty("first_ep_info", out var ep)
                    ? ep.GetInt64OrDefault("id") is long idVal && idVal > 0 ? idVal : null
                    : null;
                string newEp = item.TryGetProperty("new_ep", out var ne) ? (ne.GetStringOrNull("index_show") ?? string.Empty) : string.Empty;

                list.Add(new BangumiFollowItem(
                    SeasonId: item.GetInt64OrDefault("season_id"),
                    EpId: epId,
                    Title: item.GetStringOrNull("title") ?? string.Empty,
                    CoverUrl: NormalizeImageUrl(item.GetStringOrNull("cover")),
                    NewEpDisplay: newEp,
                    ProgressDisplay: item.GetStringOrNull("progress") ?? string.Empty));
            }
        }
        return list;
    }

    // -------------------------------------------------------------------------
    // Video Detail, PlayURL (HDR / Dolby Vision DASH), Danmaku, Actions
    // -------------------------------------------------------------------------

    public async Task<VideoDetailInfo> GetVideoDetailAsync(string bvid, CancellationToken ct = default)
    {
        string url = BiliClient.WithQuery(
            "https://api.bilibili.com/x/web-interface/view",
            new Dictionary<string, string> { ["bvid"] = bvid });
        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        var data = doc.RootElement.GetProperty("data");

        string ownerName = string.Empty, ownerFace = string.Empty;
        long ownerMid = 0;
        if (data.TryGetProperty("owner", out var owner))
        {
            ownerName = owner.GetStringOrNull("name") ?? string.Empty;
            ownerMid = owner.GetInt64OrDefault("mid");
            ownerFace = NormalizeImageUrl(owner.GetStringOrNull("face"));
        }

        long view = 0, dm = 0, like = 0, coin = 0, fav = 0;
        if (data.TryGetProperty("stat", out var stat))
        {
            view = stat.GetInt64OrDefault("view");
            dm = stat.GetInt64OrDefault("danmaku");
            like = stat.GetInt64OrDefault("like");
            coin = stat.GetInt64OrDefault("coin");
            fav = stat.GetInt64OrDefault("favorite");
        }

        var pages = new List<VideoPageItem>();
        if (data.TryGetProperty("pages", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in pArr.EnumerateArray())
            {
                pages.Add(new VideoPageItem(
                    Cid: p.GetInt64OrDefault("cid"),
                    PageNumber: p.GetInt32OrDefault("page", pages.Count + 1),
                    Title: p.GetStringOrNull("part") ?? $"P{pages.Count + 1}",
                    DurationSec: p.GetInt64OrDefault("duration")));
            }
        }

        string? seasonTitle = null;
        var seasonEpisodes = new List<VideoEpisodeItem>();
        if (data.TryGetProperty("ugc_season", out var season))
        {
            seasonTitle = season.GetStringOrNull("title");
            if (season.TryGetProperty("sections", out var secs) && secs.ValueKind == JsonValueKind.Array)
            {
                foreach (var sec in secs.EnumerateArray())
                {
                    if (!sec.TryGetProperty("episodes", out var eps) || eps.ValueKind != JsonValueKind.Array) continue;
                    foreach (var ep in eps.EnumerateArray())
                    {
                        string epBvid = ep.GetStringOrNull("bvid") ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(epBvid)) continue;
                        string epCover = ep.TryGetProperty("arc", out var arc) ? NormalizeImageUrl(arc.GetStringOrNull("pic")) : string.Empty;
                        long epDur = ep.TryGetProperty("arc", out var arc2) ? arc2.GetInt64OrDefault("duration") : 0;
                        seasonEpisodes.Add(new VideoEpisodeItem(
                            Bvid: epBvid,
                            Aid: ep.GetInt64OrDefault("aid"),
                            Cid: ep.GetInt64OrDefault("cid"),
                            Title: ep.GetStringOrNull("title") ?? epBvid,
                            CoverUrl: epCover,
                            DurationSec: epDur));
                    }
                }
            }
        }

        return new VideoDetailInfo
        {
            Bvid = data.GetStringOrNull("bvid") ?? bvid,
            Aid = data.GetInt64OrDefault("aid"),
            Cid = data.GetInt64OrDefault("cid"),
            Title = data.GetStringOrNull("title") ?? string.Empty,
            Description = data.GetStringOrNull("desc") ?? string.Empty,
            CoverUrl = NormalizeImageUrl(data.GetStringOrNull("pic")),
            OwnerName = ownerName,
            OwnerMid = ownerMid,
            OwnerFace = ownerFace,
            ViewCount = view,
            DanmakuCount = dm,
            LikeCount = like,
            CoinCount = coin,
            FavoriteCount = fav,
            PubDateSec = data.GetInt64OrDefault("pubdate"),
            ZoneName = data.GetStringOrNull("tname") ?? string.Empty,
            Pages = pages,
            SeasonTitle = seasonTitle,
            SeasonEpisodes = seasonEpisodes
        };
    }

    public async Task<List<VideoCardItem>> GetRelatedVideosAsync(string bvid, CancellationToken ct = default)
    {
        string url = BiliClient.WithQuery(
            "https://api.bilibili.com/x/web-interface/archive/related",
            new Dictionary<string, string> { ["bvid"] = bvid });
        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            return ParseVideoCardArray(arr);
        }
        return [];
    }

    public async Task<PlayUrlResult> GetPlayUrlAsync(
        string bvid,
        long cid,
        int qn = 127,
        bool isPgc = false,
        long? epId = null,
        CancellationToken ct = default)
    {
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);
        bool tryLook = !IsLoggedIn;

        JsonDocument doc;
        if (isPgc && epId is > 0)
        {
            var p = new Dictionary<string, string>
            {
                ["qn"] = qn.ToString(),
                ["fnver"] = "0",
                ["fnval"] = FullPlayFnval.ToString(),
                ["fourk"] = "1",
                ["from_client"] = "BROWSER",
                ["drm_tech_type"] = "2",
                ["ep_id"] = epId.Value.ToString()
            };
            if (!string.IsNullOrWhiteSpace(bvid)) p["bvid"] = bvid;
            if (cid > 0) p["cid"] = cid.ToString();
            if (tryLook) p["try_look"] = "1";
            string url = BiliClient.WithQuery("https://api.bilibili.com/pgc/player/web/playurl", p);
            doc = await _client.GetJsonAsync(url, includeCookies: !tryLook, origin: "https://www.bilibili.com", ct: ct).ConfigureAwait(false);
        }
        else
        {
            var p = new Dictionary<string, string>
            {
                ["bvid"] = bvid,
                ["cid"] = cid.ToString(),
                ["qn"] = qn.ToString(),
                ["fnver"] = "0",
                ["fnval"] = FullPlayFnval.ToString(),
                ["fourk"] = "1",
                ["voice_balance"] = "1",
                ["web_location"] = "1315873"
            };
            if (tryLook) p["try_look"] = "1";
            doc = await _client.GetWbiJsonAsync(
                "/x/player/wbi/playurl",
                p,
                includeCookies: !tryLook,
                origin: "https://www.bilibili.com",
                ct: ct).ConfigureAwait(false);
        }

        using (doc)
        {
            var data = doc.RootElement.TryGetProperty("data", out var d)
                ? d
                : doc.RootElement.GetProperty("result");
            return ParsePlayUrlResult(data);
        }
    }

    public async Task<PlayerExtraInfo> GetPlayerInfoAsync(string bvid, long cid, CancellationToken ct = default)
    {
        try
        {
            using var doc = await _client.GetWbiJsonAsync(
                "/x/player/wbi/v2",
                new Dictionary<string, string>
                {
                    ["bvid"] = bvid,
                    ["cid"] = cid.ToString()
                },
                includeCookies: true,
                origin: "https://www.bilibili.com",
                ct: ct).ConfigureAwait(false);

            var data = doc.RootElement.GetProperty("data");
            long lastTime = data.GetInt64OrDefault("last_play_time");
            long lastCid = data.GetInt64OrDefault("last_play_cid");
            var subs = new List<SubtitleTrackInfo>();

            if (data.TryGetProperty("subtitle", out var subObj) &&
                subObj.TryGetProperty("subtitles", out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in arr.EnumerateArray())
                {
                    string subUrl = NormalizeImageUrl(s.GetStringOrNull("subtitle_url"));
                    if (string.IsNullOrWhiteSpace(subUrl)) continue;
                    subs.Add(new SubtitleTrackInfo(
                        Id: s.GetInt64OrDefault("id"),
                        Language: s.GetStringOrNull("lan") ?? string.Empty,
                        LanguageDoc: s.GetStringOrNull("lan_doc") ?? "字幕",
                        Url: subUrl));
                }
            }
            return new PlayerExtraInfo(lastTime, lastCid, subs);
        }
        catch
        {
            return new PlayerExtraInfo(0, 0, []);
        }
    }

    public async Task<List<DanmakuItem>> GetDanmakuSegmentAsync(long cid, int segmentIndex = 1, CancellationToken ct = default)
    {
        string url = $"https://api.bilibili.com/x/v2/dm/web/seg.so?type=1&oid={cid}&segment_index={segmentIndex}";
        byte[] bytes = await _client.GetBytesAsync(url, includeCookies: true, ct).ConfigureAwait(false);
        return DanmakuProtobufParser.ParseSegReply(bytes);
    }

    public async Task ReportHeartbeatAsync(long aid, long cid, long playedTimeSec, CancellationToken ct = default)
    {
        if (!IsLoggedIn || aid <= 0 || cid <= 0) return;
        try
        {
            var form = new Dictionary<string, string>
            {
                ["aid"] = aid.ToString(),
                ["cid"] = cid.ToString(),
                ["played_time"] = playedTimeSec.ToString()
            };
            if (!string.IsNullOrWhiteSpace(_client.Cookies.Csrf))
                form["csrf"] = _client.Cookies.Csrf!;
            using var _ = await _client.PostFormJsonAsync("https://api.bilibili.com/x/click-interface/web/heartbeat", form, ct: ct).ConfigureAwait(false);
        }
        catch
        {
            // Heartbeat is best-effort.
        }
    }

    public async Task<bool> LikeVideoAsync(string bvid, bool like, CancellationToken ct = default)
    {
        string? csrf = _client.Cookies.Csrf;
        if (string.IsNullOrWhiteSpace(csrf)) return false;
        using var _ = await _client.PostFormJsonAsync(
            "https://api.bilibili.com/x/web-interface/archive/like",
            new Dictionary<string, string>
            {
                ["bvid"] = bvid,
                ["like"] = like ? "1" : "2",
                ["csrf"] = csrf
            },
            ct: ct).ConfigureAwait(false);
        return true;
    }

    // -------------------------------------------------------------------------
    // Parsers
    // -------------------------------------------------------------------------

    private static PlayUrlResult ParsePlayUrlResult(JsonElement data)
    {
        int quality = data.GetInt32OrDefault("quality", 80);
        long timeLength = data.GetInt64OrDefault("timelength");

        var videoStreams = new List<DashVideoStream>();
        var audioStreams = new List<DashAudioStream>();

        if (data.TryGetProperty("dash", out var dash) && dash.ValueKind == JsonValueKind.Object)
        {
            long dashDur = dash.GetInt64OrDefault("duration");
            if (timeLength <= 0 && dashDur > 0) timeLength = dashDur * 1000;

            if (dash.TryGetProperty("video", out var vids) && vids.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in vids.EnumerateArray())
                {
                    int qn = v.GetInt32OrDefault("id");
                    if (qn <= 0) continue;
                    string? codecs = v.GetStringOrNull("codecs");
                    string? mime = v.GetStringOrNull("mimeType") ?? v.GetStringOrNull("mime_type");
                    bool isDv = qn == 126 ||
                                (mime?.Contains("dolby-vision", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                (!string.IsNullOrWhiteSpace(codecs) &&
                                 (codecs.StartsWith("dvhe", StringComparison.OrdinalIgnoreCase) ||
                                  codecs.StartsWith("dvh1", StringComparison.OrdinalIgnoreCase) ||
                                  codecs.Contains("dovi", StringComparison.OrdinalIgnoreCase)));
                    bool isHdr = isDv || qn == 125 ||
                                 (!string.IsNullOrWhiteSpace(codecs) &&
                                  (codecs.StartsWith("hev1.2.", StringComparison.OrdinalIgnoreCase) ||
                                   codecs.StartsWith("hvc1.2.", StringComparison.OrdinalIgnoreCase)));

                    var urls = ExtractUrls(v);
                    if (urls.Count == 0) continue;
                    var (initRange, indexRange) = ExtractSegmentBase(v);

                    videoStreams.Add(new DashVideoStream
                    {
                        Qn = qn,
                        Codecid = v.GetInt32OrDefault("codecid"),
                        BaseUrl = urls[0],
                        BackupUrls = urls.Skip(1).ToList(),
                        Codecs = codecs,
                        MimeType = mime,
                        Width = v.GetInt32OrDefault("width"),
                        Height = v.GetInt32OrDefault("height"),
                        FrameRate = v.GetStringOrNull("frameRate") ?? v.GetStringOrNull("frame_rate"),
                        Bandwidth = v.GetInt64OrDefault("bandwidth"),
                        InitializationRange = initRange,
                        IndexRange = indexRange,
                        IsDolbyVision = isDv,
                        IsHdr = isHdr
                    });
                }
            }

            if (dash.TryGetProperty("audio", out var auds) && auds.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in auds.EnumerateArray())
                    TryAddAudio(a, AudioTrackKind.Normal, audioStreams);
            }

            if (dash.TryGetProperty("dolby", out var dolby) &&
                dolby.ValueKind == JsonValueKind.Object &&
                dolby.TryGetProperty("audio", out var dolbyArr) &&
                dolbyArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in dolbyArr.EnumerateArray())
                    TryAddAudio(a, AudioTrackKind.DolbyAtmos, audioStreams);
            }

            if (dash.TryGetProperty("flac", out var flac) &&
                flac.ValueKind == JsonValueKind.Object &&
                flac.TryGetProperty("audio", out var flacObj) &&
                flacObj.ValueKind == JsonValueKind.Object)
            {
                TryAddAudio(flacObj, AudioTrackKind.HiResFlac, audioStreams);
            }
        }

        var progressiveUrls = new List<string>();
        if (data.TryGetProperty("durl", out var durl) && durl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in durl.EnumerateArray())
            {
                var urls = ExtractUrls(item);
                if (urls.Count > 0) progressiveUrls.Add(urls[0]);
            }
        }

        var formats = new List<SupportFormatInfo>();
        if (data.TryGetProperty("support_formats", out var sf) && sf.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in sf.EnumerateArray())
            {
                var codecList = new List<string>();
                if (f.TryGetProperty("codecs", out var cs) && cs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in cs.EnumerateArray())
                        if (c.GetString() is { } s && !string.IsNullOrWhiteSpace(s)) codecList.Add(s);
                }
                formats.Add(new SupportFormatInfo(
                    Quality: f.GetInt32OrDefault("quality"),
                    Description: f.GetStringOrNull("description") ?? string.Empty,
                    NewDescription: f.GetStringOrNull("new_description") ?? f.GetStringOrNull("display_desc") ?? string.Empty,
                    Codecs: codecList));
            }
        }

        return new PlayUrlResult
        {
            CurrentQuality = quality,
            DurationMs = timeLength,
            VideoStreams = videoStreams,
            AudioStreams = audioStreams,
            ProgressiveUrls = progressiveUrls,
            SupportFormats = formats
        };
    }

    private static void TryAddAudio(JsonElement obj, AudioTrackKind kind, List<DashAudioStream> target)
    {
        var urls = ExtractUrls(obj);
        if (urls.Count == 0) return;
        var (initRange, indexRange) = ExtractSegmentBase(obj);
        target.Add(new DashAudioStream
        {
            Id = obj.GetInt32OrDefault("id"),
            Kind = kind,
            BaseUrl = urls[0],
            BackupUrls = urls.Skip(1).ToList(),
            Codecs = obj.GetStringOrNull("codecs"),
            MimeType = obj.GetStringOrNull("mimeType") ?? obj.GetStringOrNull("mime_type"),
            Bandwidth = obj.GetInt64OrDefault("bandwidth"),
            InitializationRange = initRange,
            IndexRange = indexRange
        });
    }

    private static (string? InitRange, string? IndexRange) ExtractSegmentBase(JsonElement obj)
    {
        if ((obj.TryGetProperty("SegmentBase", out var sb) || obj.TryGetProperty("segment_base", out sb)) &&
            sb.ValueKind == JsonValueKind.Object)
        {
            string? init = sb.GetStringOrNull("Initialization") ?? sb.GetStringOrNull("initialization");
            string? idx = sb.GetStringOrNull("indexRange") ?? sb.GetStringOrNull("index_range");
            return (init, idx);
        }
        return (null, null);
    }

    private static List<string> ExtractUrls(JsonElement obj)
    {
        var urls = new List<string>(4);
        string? primary = obj.GetStringOrNull("baseUrl") ?? obj.GetStringOrNull("base_url") ?? obj.GetStringOrNull("url");
        if (!string.IsNullOrWhiteSpace(primary)) urls.Add(primary);

        if ((obj.TryGetProperty("backupUrl", out var b) || obj.TryGetProperty("backup_url", out b)) &&
            b.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in b.EnumerateArray())
            {
                string? s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s) && !urls.Contains(s))
                    urls.Add(s);
            }
        }
        return urls;
    }

    private static List<VideoCardItem> ParseVideoCardArray(JsonElement array)
    {
        var list = new List<VideoCardItem>();
        foreach (var item in array.EnumerateArray())
        {
            string bvid = item.GetStringOrNull("bvid") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(bvid)) continue;

            string author = string.Empty;
            long authorMid = 0;
            if (item.TryGetProperty("owner", out var owner) && owner.ValueKind == JsonValueKind.Object)
            {
                author = owner.GetStringOrNull("name") ?? string.Empty;
                authorMid = owner.GetInt64OrDefault("mid");
            }
            else if (item.TryGetProperty("author", out var authProp))
            {
                author = authProp.GetString() ?? string.Empty;
                authorMid = item.GetInt64OrDefault("mid");
            }

            long view = 0, dm = 0;
            if (item.TryGetProperty("stat", out var stat) && stat.ValueKind == JsonValueKind.Object)
            {
                view = stat.GetInt64OrDefault("view");
                dm = stat.GetInt64OrDefault("danmaku");
            }
            else
            {
                view = item.GetInt64OrDefault("play");
                dm = item.GetInt64OrDefault("video_review");
            }

            string? badge = null;
            if (item.TryGetProperty("rcmd_reason", out var reason) && reason.ValueKind == JsonValueKind.Object)
            {
                badge = reason.GetStringOrNull("content");
            }

            list.Add(new VideoCardItem
            {
                Bvid = bvid,
                Aid = item.GetInt64OrDefault("aid", item.GetInt64OrDefault("id")),
                Cid = item.GetInt64OrDefault("cid"),
                Title = item.GetStringOrNull("title") ?? string.Empty,
                CoverUrl = NormalizeImageUrl(item.GetStringOrNull("pic") ?? item.GetStringOrNull("cover")),
                AuthorName = author,
                AuthorMid = authorMid,
                DurationSec = item.GetInt64OrDefault("duration"),
                ViewCount = view,
                DanmakuCount = dm,
                PubDateSec = item.GetInt64OrDefault("pubdate"),
                BadgeText = string.IsNullOrWhiteSpace(badge) ? null : badge
            });
        }
        return list;
    }

    // -------------------------------------------------------------------------
    // Video Comments (Main + Sub-replies)
    // -------------------------------------------------------------------------

    public async Task<CommentPageResult> GetCommentsAsync(
        long aid,
        int sortMode = 3,
        int nextCursor = 0,
        string? nextOffset = null,
        CancellationToken ct = default)
    {
        if (aid <= 0)
            return new CommentPageResult([], 0, 0, null, true);

        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);

        JsonDocument? doc = null;
        try
        {
            string encodedOffset = string.IsNullOrEmpty(nextOffset)
                ? string.Empty
                : JsonEncodedText.Encode(nextOffset).ToString();
            string paginationStr = $"{{\"offset\":\"{encodedOffset}\"}}";

            doc = await _client.GetWbiJsonAsync(
                "/x/v2/reply/wbi/main",
                new Dictionary<string, string>
                {
                    ["oid"] = aid.ToString(),
                    ["type"] = "1",
                    ["mode"] = sortMode.ToString(),
                    ["plat"] = "1",
                    ["seek_rpid"] = string.Empty,
                    ["web_location"] = "1315875",
                    ["pagination_str"] = paginationStr
                },
                ct: ct).ConfigureAwait(false);

            if (doc.RootElement.GetInt32OrDefault("code", -1) != 0)
            {
                doc.Dispose();
                doc = null;
            }
        }
        catch
        {
            doc?.Dispose();
            doc = null;
        }

        if (doc is null)
        {
            string fallbackUrl = BiliClient.WithQuery(
                "https://api.bilibili.com/x/v2/reply/main",
                new Dictionary<string, string>
                {
                    ["type"] = "1",
                    ["oid"] = aid.ToString(),
                    ["mode"] = sortMode.ToString(),
                    ["next"] = nextCursor.ToString(),
                    ["ps"] = "20"
                });
            doc = await _client.GetJsonAsync(fallbackUrl, ct: ct).ConfigureAwait(false);
        }

        using (doc)
        {
            if (doc.RootElement.GetInt32OrDefault("code", -1) != 0 ||
                !doc.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object)
            {
                return new CommentPageResult([], 0, nextCursor, null, true);
            }

            var items = new List<CommentItem>();
            var seen = new HashSet<long>();
            bool isFirstPage = nextCursor == 0 && string.IsNullOrEmpty(nextOffset);

            if (isFirstPage)
            {
                if (data.TryGetProperty("top", out var topObj) &&
                    topObj.ValueKind == JsonValueKind.Object &&
                    topObj.TryGetProperty("upper", out var upperEl) &&
                    upperEl.ValueKind == JsonValueKind.Object)
                {
                    var pinned = ParseCommentItem(upperEl, isPinned: true);
                    if (pinned is not null && seen.Add(pinned.Rpid))
                        items.Add(pinned);
                }

                if (data.TryGetProperty("top_replies", out var topReplies) &&
                    topReplies.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in topReplies.EnumerateArray())
                    {
                        var pinned = ParseCommentItem(el, isPinned: true);
                        if (pinned is not null && seen.Add(pinned.Rpid))
                            items.Add(pinned);
                    }
                }
            }

            if (data.TryGetProperty("replies", out var replies) && replies.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in replies.EnumerateArray())
                {
                    var item = ParseCommentItem(el, isPinned: false);
                    if (item is not null && seen.Add(item.Rpid))
                        items.Add(item);
                }
            }

            int totalCount = 0;
            int next = nextCursor;
            bool isEnd = true;
            string? parsedNextOffset = null;

            if (data.TryGetProperty("cursor", out var cursor) && cursor.ValueKind == JsonValueKind.Object)
            {
                totalCount = cursor.GetInt32OrDefault("all_count");
                next = cursor.GetInt32OrDefault("next", nextCursor);
                isEnd = cursor.TryGetProperty("is_end", out var endEl) && endEl.ValueKind == JsonValueKind.True;
                if (cursor.TryGetProperty("pagination_reply", out var pag) &&
                    pag.ValueKind == JsonValueKind.Object)
                {
                    parsedNextOffset = pag.GetStringOrNull("next_offset");
                }
            }

            if (items.Count == 0) isEnd = true;
            return new CommentPageResult(items, totalCount, next, parsedNextOffset, isEnd);
        }
    }

    public async Task<(List<CommentItem> Items, int TotalCount, bool HasMore)> GetSubCommentsAsync(
        long aid,
        long rootRpid,
        int pn = 1,
        int ps = 10,
        CancellationToken ct = default)
    {
        if (aid <= 0 || rootRpid <= 0) return ([], 0, false);

        string url = BiliClient.WithQuery(
            "https://api.bilibili.com/x/v2/reply/reply",
            new Dictionary<string, string>
            {
                ["type"] = "1",
                ["oid"] = aid.ToString(),
                ["root"] = rootRpid.ToString(),
                ["pn"] = pn.ToString(),
                ["ps"] = ps.ToString()
            });

        using var doc = await _client.GetJsonAsync(url, ct: ct).ConfigureAwait(false);
        if (doc.RootElement.GetInt32OrDefault("code", -1) != 0 ||
            !doc.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object)
        {
            return ([], 0, false);
        }

        var items = new List<CommentItem>();
        if (data.TryGetProperty("replies", out var replies) && replies.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in replies.EnumerateArray())
            {
                var item = ParseCommentItem(el, isPinned: false);
                if (item is not null)
                    items.Add(item);
            }
        }

        int total = 0;
        if (data.TryGetProperty("page", out var page) && page.ValueKind == JsonValueKind.Object)
            total = page.GetInt32OrDefault("count");

        bool hasMore = items.Count > 0 && (pn * ps) < total;
        return (items, total, hasMore);
    }

    // -------------------------------------------------------------------------
    // UP Space Profile, Uploads & Follow Relation
    // -------------------------------------------------------------------------

    public async Task<UpSpaceInfo> GetUpSpaceInfoAsync(long mid, CancellationToken ct = default)
    {
        if (mid <= 0) throw new ArgumentOutOfRangeException(nameof(mid));
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);

        string name = string.Empty;
        string face = string.Empty;
        string sign = string.Empty;
        int level = 0;
        string official = string.Empty;
        long followers = 0;
        long following = 0;
        bool isFollowed = false;

        // 1. Primary WBI space info; fallback to web-interface/card if WBI anti-bot rejects
        bool gotProfile = false;
        try
        {
            using var accDoc = await _client.GetWbiJsonAsync(
                "/x/space/wbi/acc/info",
                new Dictionary<string, string> { ["mid"] = mid.ToString() },
                origin: "https://space.bilibili.com",
                ct: ct).ConfigureAwait(false);

            if (accDoc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                name = data.GetStringOrNull("name") ?? string.Empty;
                face = NormalizeImageUrl(data.GetStringOrNull("face"));
                sign = data.GetStringOrNull("sign") ?? string.Empty;
                level = data.GetInt32OrDefault("level");
                isFollowed = data.GetBooleanOrDefault("is_followed");
                if (data.TryGetProperty("official", out var off) && off.ValueKind == JsonValueKind.Object)
                    official = off.GetStringOrNull("title") ?? string.Empty;
                gotProfile = !string.IsNullOrWhiteSpace(name);
            }
        }
        catch
        {
            // Fallback below
        }

        if (!gotProfile)
        {
            try
            {
                string cardUrl = BiliClient.WithQuery(
                    "https://api.bilibili.com/x/web-interface/card",
                    new Dictionary<string, string> { ["mid"] = mid.ToString(), ["photo"] = "true" });
                using var cardDoc = await _client.GetJsonAsync(cardUrl, ct: ct).ConfigureAwait(false);
                if (cardDoc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                {
                    isFollowed = data.GetBooleanOrDefault("following");
                    followers = data.GetInt64OrDefault("follower");
                    if (data.TryGetProperty("card", out var card) && card.ValueKind == JsonValueKind.Object)
                    {
                        name = card.GetStringOrNull("name") ?? name;
                        face = NormalizeImageUrl(card.GetStringOrNull("face"));
                        sign = card.GetStringOrNull("sign") ?? sign;
                        following = card.GetInt64OrDefault("attention");
                        if (card.TryGetProperty("level_info", out var lvl) && lvl.ValueKind == JsonValueKind.Object)
                            level = lvl.GetInt32OrDefault("current_level");
                        if (card.TryGetProperty("Official", out var off) && off.ValueKind == JsonValueKind.Object)
                            official = off.GetStringOrNull("title") ?? string.Empty;
                    }
                }
            }
            catch
            {
                // Keep partial info
            }
        }

        // 2. Follower / following counts
        if (followers <= 0)
        {
            try
            {
                string statUrl = BiliClient.WithQuery(
                    "https://api.bilibili.com/x/relation/stat",
                    new Dictionary<string, string> { ["vmid"] = mid.ToString() });
                using var statDoc = await _client.GetJsonAsync(statUrl, ct: ct).ConfigureAwait(false);
                if (statDoc.RootElement.TryGetProperty("data", out var statData) && statData.ValueKind == JsonValueKind.Object)
                {
                    followers = statData.GetInt64OrDefault("follower");
                    following = statData.GetInt64OrDefault("following");
                }
            }
            catch
            {
                // Ignore stat failure
            }
        }

        // 3. Exact follow state when logged in
        if (IsLoggedIn && !isFollowed)
        {
            try
            {
                string relUrl = BiliClient.WithQuery(
                    "https://api.bilibili.com/x/relation",
                    new Dictionary<string, string> { ["fid"] = mid.ToString() });
                using var relDoc = await _client.GetJsonAsync(relUrl, ct: ct).ConfigureAwait(false);
                if (relDoc.RootElement.TryGetProperty("data", out var relData) && relData.ValueKind == JsonValueKind.Object)
                {
                    int attr = relData.GetInt32OrDefault("attribute");
                    isFollowed = attr is 2 or 6;
                }
            }
            catch
            {
                // Ignore relation failure
            }
        }

        return new UpSpaceInfo
        {
            Mid = mid,
            Name = string.IsNullOrWhiteSpace(name) ? $"UP {mid}" : name,
            FaceUrl = face,
            Sign = sign,
            Level = level,
            OfficialTitle = official,
            Followers = followers,
            Following = following,
            IsFollowed = isFollowed
        };
    }

    public async Task<UpVideosPageResult> GetUpVideosAsync(
        long mid,
        string order = "pubdate",
        string? keyword = null,
        int pn = 1,
        int ps = 30,
        string? dynamicOffset = null,
        CancellationToken ct = default)
    {
        if (mid <= 0) return new UpVideosPageResult([], 0, false);
        await _client.EnsureFingerprintCookiesAsync(ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(dynamicOffset))
        {
            var (dynItems, nextOff, dynMore) = await GetDynamicVideosAsync(dynamicOffset, mid, ct).ConfigureAwait(false);
            return new UpVideosPageResult(dynItems, 0, dynMore, nextOff, UsedDynamicFallback: true);
        }

        var query = new Dictionary<string, string>
        {
            ["mid"] = mid.ToString(),
            ["ps"] = ps.ToString(),
            ["pn"] = pn.ToString(),
            ["tid"] = "0",
            ["order"] = string.IsNullOrWhiteSpace(order) ? "pubdate" : order,
            ["platform"] = "web",
            ["web_location"] = "1550101"
        };
        if (!string.IsNullOrWhiteSpace(keyword))
            query["keyword"] = keyword.Trim();

        try
        {
            using var doc = await _client.GetWbiJsonAsync(
                "/x/space/wbi/arc/search",
                query,
                origin: "https://space.bilibili.com",
                ct: ct).ConfigureAwait(false);

            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return new UpVideosPageResult([], 0, false);

            var items = new List<VideoCardItem>();
            if (data.TryGetProperty("list", out var listObj) &&
                listObj.ValueKind == JsonValueKind.Object &&
                listObj.TryGetProperty("vlist", out var vlist) &&
                vlist.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in vlist.EnumerateArray())
                {
                    string bvid = el.GetStringOrNull("bvid") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(bvid)) continue;

                    long play = el.TryGetProperty("play", out var playEl)
                        ? (playEl.ValueKind == JsonValueKind.String
                            ? ParseCountText(playEl.GetString())
                            : el.GetInt64OrDefault("play"))
                        : 0;

                    items.Add(new VideoCardItem
                    {
                        Bvid = bvid,
                        Aid = el.GetInt64OrDefault("aid"),
                        Title = el.GetStringOrNull("title") ?? string.Empty,
                        CoverUrl = NormalizeImageUrl(el.GetStringOrNull("pic")),
                        AuthorName = el.GetStringOrNull("author") ?? string.Empty,
                        AuthorMid = el.GetInt64OrDefault("mid", mid),
                        DurationSec = ParseDurationString(el.GetStringOrNull("length")),
                        ViewCount = play,
                        DanmakuCount = el.GetInt64OrDefault("video_review"),
                        PubDateSec = el.GetInt64OrDefault("created")
                    });
                }
            }

            int total = 0;
            if (data.TryGetProperty("page", out var pageObj) && pageObj.ValueKind == JsonValueKind.Object)
                total = pageObj.GetInt32OrDefault("count");

            bool hasMore = items.Count > 0 && (total == 0 ? items.Count >= ps : pn * ps < total);
            return new UpVideosPageResult(items, total, hasMore);
        }
        catch when (pn == 1 && string.IsNullOrWhiteSpace(keyword) && string.Equals(order, "pubdate", StringComparison.OrdinalIgnoreCase))
        {
            // Seamless fallback to space dynamic video feed if /x/space/wbi/arc/search hits WBI rate limit
            var (dynItems, nextOff, dynMore) = await GetDynamicVideosAsync(null, mid, ct).ConfigureAwait(false);
            return new UpVideosPageResult(dynItems, dynItems.Count, dynMore, nextOff, UsedDynamicFallback: true);
        }
    }

    public async Task<bool> ModifyRelationAsync(long fid, bool follow, CancellationToken ct = default)
    {
        if (fid <= 0) return false;
        string csrf = _client.Cookies.Csrf ?? string.Empty;
        if (string.IsNullOrEmpty(csrf))
            throw new InvalidOperationException("请先登录账号后再关注 UP 主。");

        using var _ = await _client.PostFormJsonAsync(
            "https://api.bilibili.com/x/relation/modify",
            new Dictionary<string, string>
            {
                ["fid"] = fid.ToString(),
                ["act"] = follow ? "1" : "2",
                ["re_src"] = "11",
                ["csrf"] = csrf
            },
            ct: ct).ConfigureAwait(false);
        return true;
    }

    private static CommentItem? ParseCommentItem(JsonElement el, bool isPinned)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        long rpid = el.GetInt64OrDefault("rpid");
        if (rpid <= 0) return null;

        string author = string.Empty;
        string avatar = string.Empty;
        long mid = el.GetInt64OrDefault("mid");
        int level = 0;
        if (el.TryGetProperty("member", out var member) && member.ValueKind == JsonValueKind.Object)
        {
            author = member.GetStringOrNull("uname") ?? string.Empty;
            avatar = NormalizeImageUrl(member.GetStringOrNull("avatar"));
            if (member.TryGetProperty("level_info", out var lvl) && lvl.ValueKind == JsonValueKind.Object)
                level = lvl.GetInt32OrDefault("current_level");
        }

        string message = string.Empty;
        if (el.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object)
            message = content.GetStringOrNull("message") ?? string.Empty;

        string timeDesc = string.Empty;
        string location = string.Empty;
        if (el.TryGetProperty("reply_control", out var rc) && rc.ValueKind == JsonValueKind.Object)
        {
            timeDesc = rc.GetStringOrNull("time_desc") ?? string.Empty;
            location = rc.GetStringOrNull("location") ?? string.Empty;
        }

        long ctime = el.GetInt64OrDefault("ctime");
        if (string.IsNullOrWhiteSpace(timeDesc) && ctime > 0)
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(ctime).ToLocalTime();
            timeDesc = dt.ToString("yyyy-MM-dd HH:mm");
        }

        bool upLiked = el.TryGetProperty("up_action", out var upAct) &&
                       upAct.ValueKind == JsonValueKind.Object &&
                       upAct.TryGetProperty("like", out var likeEl) &&
                       likeEl.ValueKind == JsonValueKind.True;

        var subs = new List<CommentItem>();
        if (el.TryGetProperty("replies", out var subArr) && subArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var subEl in subArr.EnumerateArray())
            {
                var sub = ParseCommentItem(subEl, isPinned: false);
                if (sub is not null)
                    subs.Add(sub);
            }
        }

        return new CommentItem
        {
            Rpid = rpid,
            RootId = el.GetInt64OrDefault("root"),
            Mid = mid,
            AuthorName = author,
            AvatarUrl = avatar,
            Level = level,
            Message = message,
            LikeCount = el.GetInt64OrDefault("like"),
            CtimeSec = ctime,
            TimeDesc = timeDesc,
            Location = location,
            IsPinned = isPinned,
            UpLiked = upLiked,
            SubReplyCount = el.GetInt32OrDefault("rcount"),
            SubReplies = subs
        };
    }

    public static string NormalizeImageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        string trimmed = url.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal)) return "https:" + trimmed;
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return "https://" + trimmed[7..];
        return trimmed;
    }

    private static long ParseDurationString(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var parts = text.Split(':');
        long total = 0;
        foreach (string p in parts)
        {
            if (long.TryParse(p, out long val))
                total = total * 60 + val;
            else
                return 0;
        }
        return total;
    }

    private static long ParseCountText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        string t = text.Trim();
        if (t.EndsWith('万') && double.TryParse(t[..^1], out double w))
            return (long)(w * 10000);
        return long.TryParse(t, out long n) ? n : 0;
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTagRegex();
}
