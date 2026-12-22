using BiliVision.Core.Api;
using BiliVision.Core.Auth;
using BiliVision.Core.Models;
using BiliVision.Core.Settings;

namespace BiliVision;

public static class AppServices
{
    public static CookieStore Cookies { get; } = new();
    public static SettingsStore Settings { get; } = new();
    public static BiliClient Client { get; } = new(Cookies);
    public static BiliApiService Api { get; } = new(Client);

    public static UserNavInfo CurrentUser { get; private set; } = new();
    public static event Action<UserNavInfo>? UserChanged;

    public static async Task RefreshUserAsync()
    {
        try
        {
            var user = await Api.GetNavUserAsync();
            CurrentUser = user;
            UserChanged?.Invoke(user);
        }
        catch
        {
            // Keep previous state on transient network failure.
        }
    }
}

public sealed record PlayerNavigationArgs
{
    public string? LocalMfFile {get;init;}
    public string Bvid { get; init; } = string.Empty;
    public long Aid { get; init; }
    public long Cid { get; init; }
    public string Title { get; init; } = string.Empty;
    public bool IsLive { get; init; }
    public long LiveRoomId { get; init; }
    public string LiveStreamer { get; init; } = string.Empty;
    public bool IsBangumi { get; init; }
    public long? EpId { get; init; }
}

public sealed record SearchNavigationArgs(string Keyword);
public sealed record HomeModeArgs(bool PopularOnly);
public sealed record UpSpaceNavigationArgs(long Mid, string? InitialName = null, string? InitialFaceUrl = null);
