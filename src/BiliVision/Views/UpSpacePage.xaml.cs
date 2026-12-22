using System.Collections.ObjectModel;
using System.Diagnostics;
using BiliVision.Core;
using BiliVision.Core.Models;
using BiliVision.Models;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;

namespace BiliVision.Views;

public sealed partial class UpSpacePage : Page, IRefreshablePage, IVideoCardHostPage
{
    private readonly ObservableCollection<VideoCardDisplay> _items = [];
    private readonly HashSet<string> _seenBvids = new(StringComparer.Ordinal);
    private ScrollViewer? _scrollViewer;

    private long _mid;
    private string _order = "pubdate";
    private string _keyword = string.Empty;
    private int _page = 1;
    private int _totalCount;
    private bool _hasMore = true;
    private string? _dynamicOffset;
    private bool _loading;
    private bool _isFollowed;
    private bool _followBusy;

    private double _savedScrollOffset;
    private string? _lastFocusedBvid;

    public UiScaleService UiScale => UiScaleService.Current;

    public UpSpacePage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        BiliVision.Controls.AdaptiveCardGrid.Attach(VideoGrid);
        VideoGrid.ItemsSource = _items;
        VideoGrid.Loaded += OnGridLoaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is UpSpaceNavigationArgs args && args.Mid > 0)
        {
            if (args.Mid != _mid)
            {
                _mid = args.Mid;
                _order = "pubdate";
                _keyword = string.Empty;
                _page = 1;
                _totalCount = 0;
                _hasMore = true;
                _dynamicOffset = null;
                _savedScrollOffset = 0;
                _lastFocusedBvid = null;
                _items.Clear();
                _seenBvids.Clear();
                SpaceSearchBox.Text = string.Empty;

                UpNameText.Text = string.IsNullOrWhiteSpace(args.InitialName) ? $"UP {_mid}" : args.InitialName;
                UpAvatar.DisplayName = UpNameText.Text;
                if (!string.IsNullOrWhiteSpace(args.InitialFaceUrl) &&
                    Uri.TryCreate(args.InitialFaceUrl, UriKind.Absolute, out var faceUri))
                {
                    UpAvatar.ProfilePicture = new BitmapImage(faceUri) { DecodePixelWidth = 128 };
                }
                else
                {
                    UpAvatar.ProfilePicture = null;
                }
                UpStatsText.Text = "正在加载 UP 主信息...";
                UpSignText.Text = string.Empty;
                UpLevelBadge.Visibility = Visibility.Collapsed;
                UpOfficialBadge.Visibility = Visibility.Collapsed;
                UpdateSortButtonStyles();
                UpdateFollowButtonUi();

                _ = LoadSpaceProfileAsync(_mid);
                _ = LoadVideosAsync(reset: true);
            }
            else if (e.NavigationMode == NavigationMode.Back)
            {
                RestoreScrollAndFocus();
            }
        }
        else if (e.NavigationMode == NavigationMode.Back)
        {
            RestoreScrollAndFocus();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_scrollViewer is not null)
            _savedScrollOffset = _scrollViewer.VerticalOffset;
    }

    public void RecordFocusedCard(VideoCardDisplay card)
    {
        _lastFocusedBvid = card.Source.Bvid;
    }

    public void RestoreScrollAndFocus()
    {
        double targetOffset = _savedScrollOffset;
        string? targetBvid = _lastFocusedBvid;
        VideoGridFocusHelper.RestoreFocus(this, VideoGrid, _scrollViewer, _items, targetOffset, targetBvid);
    }

    public void RefreshFromGamepad()
    {
        _savedScrollOffset = 0;
        _lastFocusedBvid = null;
        _ = LoadSpaceProfileAsync(_mid);
        _ = LoadVideosAsync(reset: true);
    }

    private void OnGridLoaded(object sender, RoutedEventArgs e)
    {
        if (_scrollViewer is not null) return;
        _scrollViewer = HomePage.FindScrollViewer(VideoGrid);
        if (_scrollViewer is not null)
            _scrollViewer.ViewChanged += OnScrollViewChanged;
    }

    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_scrollViewer is null || _loading || !_hasMore) return;
        if (_scrollViewer.VerticalOffset >= _scrollViewer.ScrollableHeight - 400)
            _ = LoadVideosAsync(reset: false);
    }

    private async Task LoadSpaceProfileAsync(long mid)
    {
        try
        {
            var info = await AppServices.Api.GetUpSpaceInfoAsync(mid);
            if (mid != _mid) return;

            UpNameText.Text = info.Name;
            UpAvatar.DisplayName = info.Name;
            if (!string.IsNullOrWhiteSpace(info.FaceUrl) &&
                Uri.TryCreate(info.FaceUrl, UriKind.Absolute, out var uri))
            {
                UpAvatar.ProfilePicture = new BitmapImage(uri) { DecodePixelWidth = 144 };
            }

            if (info.Level > 0)
            {
                UpLevelText.Text = $"LV{info.Level}";
                UpLevelBadge.Visibility = Visibility.Visible;
            }
            else
            {
                UpLevelBadge.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(info.OfficialTitle))
            {
                UpOfficialText.Text = info.OfficialTitle;
                UpOfficialBadge.Visibility = Visibility.Visible;
            }
            else
            {
                UpOfficialBadge.Visibility = Visibility.Collapsed;
            }

            string countSuffix = _totalCount > 0 ? $" · {_totalCount} 个投稿" : string.Empty;
            UpStatsText.Text = $"{FormatUtils.FormatCount(info.Followers)} 粉丝 · {FormatUtils.FormatCount(info.Following)} 关注{countSuffix}";
            UpSignText.Text = string.IsNullOrWhiteSpace(info.Sign) ? "这个人很懒，什么都没有写~" : info.Sign;

            _isFollowed = info.IsFollowed;
            UpdateFollowButtonUi();
        }
        catch (Exception ex)
        {
            AppLog.Warn("UpSpacePage", $"LoadSpaceProfileAsync({mid}) failed: {ex.Message}");
        }
    }

    private async Task LoadVideosAsync(bool reset)
    {
        if (_loading || _mid <= 0) return;
        _loading = true;
        ErrorBar.IsOpen = false;
        EmptyStateText.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;

        long targetMid = _mid;
        if (reset)
        {
            _page = 1;
            _hasMore = true;
            _dynamicOffset = null;
            _items.Clear();
            _seenBvids.Clear();
        }

        try
        {
            var res = await AppServices.Api.GetUpVideosAsync(
                mid: targetMid,
                order: _order,
                keyword: _keyword,
                pn: _page,
                ps: 30,
                dynamicOffset: _dynamicOffset);

            if (targetMid != _mid) return;

            int added = 0;
            foreach (var v in res.Items)
            {
                if (_seenBvids.Add(v.Bvid))
                {
                    _items.Add(new VideoCardDisplay(v));
                    added++;
                }
            }

            if (res.TotalCount > 0)
            {
                _totalCount = res.TotalCount;
                UploadsTitleText.Text = string.IsNullOrWhiteSpace(_keyword)
                    ? $"全部投稿 ({_totalCount})"
                    : $"搜索「{_keyword}」({_totalCount})";
            }
            else if (reset)
            {
                UploadsTitleText.Text = string.IsNullOrWhiteSpace(_keyword)
                    ? $"全部投稿 ({_items.Count})"
                    : $"搜索「{_keyword}」({_items.Count})";
            }

            _dynamicOffset = res.NextDynamicOffset;
            _hasMore = res.HasMore && added > 0;
            if (!res.UsedDynamicFallback)
                _page++;

            EmptyStateText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (reset)
                _scrollViewer?.ChangeView(null, 0, null, disableAnimation: true);

            AppLog.Info("UpSpacePage", $"Loaded mid={targetMid} order={_order} kw='{_keyword}' added={added} total={_items.Count} fallback={res.UsedDynamicFallback}");
        }
        catch (Exception ex)
        {
            AppLog.Error("UpSpacePage", $"LoadVideosAsync({targetMid}) failed", ex);
            ErrorBar.Message = $"加载投稿失败：{ex.Message}";
            ErrorBar.IsOpen = true;
            EmptyStateText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _loading = false;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateSortButtonStyles()
    {
        var subtle = Application.Current.Resources["SubtleButtonStyle"] as Style;
        var accent = Application.Current.Resources["AccentButtonStyle"] as Style;
        SortPubdateBtn.Style = _order == "pubdate" ? accent : subtle;
        SortClickBtn.Style = _order == "click" ? accent : subtle;
        SortStowBtn.Style = _order == "stow" ? accent : subtle;
    }

    private void UpdateFollowButtonUi()
    {
        var accent = Application.Current.Resources["AccentButtonStyle"] as Style;
        if (_isFollowed)
        {
            FollowBtn.Style = null;
            FollowBtnIcon.Glyph = "\uE73E";
            FollowBtnText.Text = "已关注";
        }
        else
        {
            FollowBtn.Style = accent;
            FollowBtnIcon.Glyph = "\uE710";
            FollowBtnText.Text = "关注";
        }
    }

    private async void FollowBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_followBusy || _mid <= 0) return;
        if (!AppServices.Api.IsLoggedIn)
        {
            ErrorBar.Severity = InfoBarSeverity.Informational;
            ErrorBar.Message = "请先在「我的」页面扫码登录后再关注 UP 主。";
            ErrorBar.IsOpen = true;
            return;
        }

        _followBusy = true;
        FollowBtn.IsEnabled = false;
        bool nextFollow = !_isFollowed;
        try
        {
            await AppServices.Api.ModifyRelationAsync(_mid, nextFollow);
            _isFollowed = nextFollow;
            UpdateFollowButtonUi();
            _ = LoadSpaceProfileAsync(_mid);
        }
        catch (Exception ex)
        {
            ErrorBar.Severity = InfoBarSeverity.Error;
            ErrorBar.Message = $"关注操作失败：{ex.Message}";
            ErrorBar.IsOpen = true;
        }
        finally
        {
            _followBusy = false;
            FollowBtn.IsEnabled = true;
        }
    }

    private void SortBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string ord && !string.Equals(ord, _order, StringComparison.Ordinal))
        {
            _order = ord;
            UpdateSortButtonStyles();
            _ = LoadVideosAsync(reset: true);
        }
    }

    private void SpaceSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _keyword = (args.QueryText ?? sender.Text ?? string.Empty).Trim();
        _ = LoadVideosAsync(reset: true);
    }

    private void SpaceSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput &&
            string.IsNullOrWhiteSpace(sender.Text) &&
            !string.IsNullOrWhiteSpace(_keyword))
        {
            _keyword = string.Empty;
            _ = LoadVideosAsync(reset: true);
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => RefreshFromGamepad();

    private void OpenInBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (_mid <= 0) return;
        try
        {
            Process.Start(new ProcessStartInfo($"https://space.bilibili.com/{_mid}") { UseShellExecute = true });
        }
        catch { }
    }

    private void VideoGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is VideoCardDisplay card)
        {
            _lastFocusedBvid = card.Source.Bvid;
            App.MainWin?.NavigateToPlayer(new PlayerNavigationArgs
            {
                Bvid = card.Source.Bvid,
                Aid = card.Source.Aid,
                Cid = card.Source.Cid,
                Title = card.Source.Title,
                IsBangumi = card.Source.IsBangumi,
                EpId = card.Source.EpId
            });
        }
    }
}
