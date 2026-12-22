using BiliVision.Core;
using BiliVision.Core.Models;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace BiliVision.Models;

public sealed class VideoCardDisplay
{
    private BitmapImage? _coverImage;
    private bool _coverCreated;

    public UiScaleService Scale => UiScaleService.Current;
    public VideoCardItem Source { get; }
    public string Title => Source.Title;
    public string AuthorName => Source.AuthorName;
    public long AuthorMid => Source.AuthorMid;
    public bool HasAuthorSpace => Source.AuthorMid > 0;
    public string DurationText => FormatUtils.FormatDuration(Source.DurationSec);
    public string StatsText => $"{FormatUtils.FormatCount(Source.ViewCount)} 播放 · {FormatUtils.FormatCount(Source.DanmakuCount)} 弹幕";
    public string PubDateText => FormatUtils.FormatPubDate(Source.PubDateSec);
    public Visibility PubDateVisibility => Source.PubDateSec > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string BadgeText => Source.BadgeText ?? string.Empty;
    public Visibility BadgeVisibility => string.IsNullOrWhiteSpace(Source.BadgeText) ? Visibility.Collapsed : Visibility.Visible;
    public BitmapImage? CoverImage
    {
        get
        {
            if (!_coverCreated)
            {
                _coverCreated = true;
                string url = FormatUtils.ToThumbnailUrl(Source.CoverUrl, 640, 360);
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    _coverImage = new BitmapImage(uri)
                    {
                        DecodePixelWidth = 480,
                        DecodePixelType = DecodePixelType.Physical
                    };
                }
            }
            return _coverImage;
        }
    }

    public VideoCardDisplay(VideoCardItem item)
    {
        Source = item;
    }
}

public sealed class LiveRoomDisplay
{
    private BitmapImage? _coverImage;
    private bool _coverCreated;

    public UiScaleService Scale => UiScaleService.Current;
    public LiveRoomItem Source { get; }
    public string Title => Source.Title;
    public string Uname => Source.Uname;
    public string AreaName => Source.AreaName;
    public string OnlineText => $"{FormatUtils.FormatCount(Source.Online)} 人气";
    public BitmapImage? CoverImage
    {
        get
        {
            if (!_coverCreated)
            {
                _coverCreated = true;
                string url = FormatUtils.ToThumbnailUrl(Source.CoverUrl, 640, 360);
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    _coverImage = new BitmapImage(uri)
                    {
                        DecodePixelWidth = 480,
                        DecodePixelType = DecodePixelType.Physical
                    };
                }
            }
            return _coverImage;
        }
    }

    public LiveRoomDisplay(LiveRoomItem item)
    {
        Source = item;
    }
}

public sealed class DynamicUpDisplay
{
    private BitmapImage? _avatarImage;
    private bool _avatarCreated;

    public DynamicUpItem Source { get; }
    public long Mid => Source.Mid;
    public string Uname => Source.Uname;
    public bool IsAll => Source.IsAll;
    public Visibility HasUpdateVisibility => Source.HasUpdate ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AllIconVisibility => Source.IsAll ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AvatarVisibility => Source.IsAll ? Visibility.Collapsed : Visibility.Visible;
    public BitmapImage? AvatarImage
    {
        get
        {
            if (!_avatarCreated)
            {
                _avatarCreated = true;
                if (!Source.IsAll)
                {
                    string url = FormatUtils.ToThumbnailUrl(Source.FaceUrl, 96, 96);
                    if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    {
                        _avatarImage = new BitmapImage(uri)
                        {
                            DecodePixelWidth = 96,
                            DecodePixelType = DecodePixelType.Physical
                        };
                    }
                }
            }
            return _avatarImage;
        }
    }

    public DynamicUpDisplay(DynamicUpItem item)
    {
        Source = item;
    }
}

public sealed class SearchTrendingDisplay
{
    private BitmapImage? _iconImage;
    private bool _iconCreated;

    public UiScaleService Scale => UiScaleService.Current;
    public SearchTrendingItem Source { get; }
    public int Rank => Source.Rank;
    public string RankText => Source.Rank.ToString();
    public string ShowName => Source.ShowName;
    public string Keyword => Source.Keyword;
    public bool IsTopThree => Source.Rank <= 3;
    private static readonly SolidColorBrush Rank1Brush = new(Color.FromArgb(255, 251, 114, 153));
    private static readonly SolidColorBrush Rank2Brush = new(Color.FromArgb(255, 255, 159, 67));
    private static readonly SolidColorBrush Rank3Brush = new(Color.FromArgb(255, 245, 197, 66));
    private static readonly SolidColorBrush RankOtherBrush = new(Color.FromArgb(180, 180, 188, 200));

    public Brush RankBrush => Source.Rank switch
    {
        1 => Rank1Brush,
        2 => Rank2Brush,
        3 => Rank3Brush,
        _ => RankOtherBrush
    };
    public Visibility IconVisibility => string.IsNullOrWhiteSpace(Source.IconUrl) ? Visibility.Collapsed : Visibility.Visible;
    public BitmapImage? IconImage
    {
        get
        {
            if (!_iconCreated)
            {
                _iconCreated = true;
                if (Uri.TryCreate(Source.IconUrl, UriKind.Absolute, out var uri))
                    _iconImage = new BitmapImage(uri) { DecodePixelHeight = 28 };
            }
            return _iconImage;
        }
    }

    public SearchTrendingDisplay(SearchTrendingItem source) => Source = source;
}

public sealed class SearchUserDisplay
{
    private BitmapImage? _avatarImage;
    private bool _avatarCreated;

    public UiScaleService Scale => UiScaleService.Current;
    public SearchUserItem Source { get; }
    public long Mid => Source.Mid;
    public string Name => Source.Name;
    public string StatsText => $"{FormatUtils.FormatCount(Source.Fans)} 粉丝 · {Source.Videos} 投稿 · LV{Source.Level}";
    public string BioText => !string.IsNullOrWhiteSpace(Source.OfficialTitle)
        ? Source.OfficialTitle
        : (string.IsNullOrWhiteSpace(Source.Sign) ? "这个人很懒，什么都没有写" : Source.Sign);
    public BitmapImage? AvatarImage
    {
        get
        {
            if (!_avatarCreated)
            {
                _avatarCreated = true;
                string url = FormatUtils.ToThumbnailUrl(Source.FaceUrl, 128, 128);
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    _avatarImage = new BitmapImage(uri)
                    {
                        DecodePixelWidth = 128,
                        DecodePixelType = DecodePixelType.Physical
                    };
                }
            }
            return _avatarImage;
        }
    }

    public SearchUserDisplay(SearchUserItem source) => Source = source;
}
