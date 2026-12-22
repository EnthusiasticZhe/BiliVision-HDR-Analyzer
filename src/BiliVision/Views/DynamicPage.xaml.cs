using System.Collections.ObjectModel;
using BiliVision.Core.Models;
using BiliVision.Models;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace BiliVision.Views;

public sealed partial class DynamicPage : Page, IRefreshablePage, IVideoCardHostPage
{
    private readonly ObservableCollection<DynamicUpDisplay> _ups = [];
    private readonly ObservableCollection<VideoCardDisplay> _items = [];
    private long? _selectedHostMid;
    private string? _offset;
    private bool _hasMore = true;
    private bool _loading;
    private bool _suppressUpSelection;
    private ScrollViewer? _sv;
    private double _savedScrollOffset;
    private string? _lastFocusedBvid;

    public DynamicPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        BiliVision.Controls.AdaptiveCardGrid.Attach(VideoGrid);
        UpFilterStrip.ItemsSource = _ups;
        VideoGrid.ItemsSource = _items;
        VideoGrid.Loaded += (_, _) =>
        {
            if (_sv is not null) return;
            _sv = HomePage.FindScrollViewer(VideoGrid);
            if (_sv is not null)
                _sv.ViewChanged += (_, _) =>
                {
                    if (!_loading && _hasMore && _sv.VerticalOffset >= _sv.ScrollableHeight - 350)
                        _ = LoadFeedAsync(reset: false);
                };
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.NavigationMode == NavigationMode.Back && _items.Count > 0)
        {
            VideoGridFocusHelper.RestoreFocus(this, VideoGrid, _sv, _items, _savedScrollOffset, _lastFocusedBvid);
            return;
        }
        if (_items.Count == 0 || !AppServices.Api.IsLoggedIn)
            _ = LoadPortalAndFeedAsync();
        else
            VideoGridFocusHelper.RestoreFocus(this, VideoGrid, _sv, _items, _savedScrollOffset, _lastFocusedBvid);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_sv is not null)
            _savedScrollOffset = _sv.VerticalOffset;
    }

    public void RecordFocusedCard(VideoCardDisplay card) => _lastFocusedBvid = card.Source.Bvid;

    private async Task LoadPortalAndFeedAsync()
    {
        if (!AppServices.Api.IsLoggedIn)
        {
            _ups.Clear();
            _items.Clear();
            LoginPrompt.Visibility = Visibility.Visible;
            return;
        }

        LoginPrompt.Visibility = Visibility.Collapsed;
        _ = LoadPortalUpsAsync();
        await LoadFeedAsync(reset: true);
    }

    private async Task LoadPortalUpsAsync()
    {
        try
        {
            var portalUps = await AppServices.Api.GetDynamicPortalUpsAsync();
            _suppressUpSelection = true;
            _ups.Clear();
            _ups.Add(new DynamicUpDisplay(new DynamicUpItem(0, "全部动态", string.Empty, false, IsAll: true)));
            foreach (var u in portalUps)
                _ups.Add(new DynamicUpDisplay(u));
            UpFilterStrip.SelectedIndex = 0;
            _suppressUpSelection = false;
            AppLog.Info("DynamicPage", $"Loaded portal UPs count={portalUps.Count}");
        }
        catch (Exception ex)
        {
            _suppressUpSelection = false;
            AppLog.Warn("DynamicPage", $"LoadPortalUpsAsync failed: {ex.Message}");
        }
    }

    private void UpFilterStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUpSelection) return;
        if (UpFilterStrip.SelectedItem is DynamicUpDisplay up)
            SelectUpFilter(up);
    }

    private void UpFilterStrip_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not DynamicUpDisplay up) return;
        if (!ReferenceEquals(UpFilterStrip.SelectedItem, up))
        {
            _suppressUpSelection = true;
            try { UpFilterStrip.SelectedItem = up; }
            finally { _suppressUpSelection = false; }
        }
        SelectUpFilter(up);
    }

    private void SelectUpFilter(DynamicUpDisplay up)
    {
        long? nextMid = up.IsAll ? null : up.Mid;
        if (_loading && _selectedHostMid == nextMid) return;
        _selectedHostMid = nextMid;
        _ = LoadFeedAsync(reset: true);
    }

    private async Task LoadFeedAsync(bool reset)
    {
        if (!AppServices.Api.IsLoggedIn)
        {
            _items.Clear();
            LoginPrompt.Visibility = Visibility.Visible;
            return;
        }

        LoginPrompt.Visibility = Visibility.Collapsed;
        if (_loading) return;
        _loading = true;
        ErrorBar.IsOpen = false;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;

        try
        {
            if (reset) { _offset = null; _hasMore = true; _items.Clear(); }
            var (items, nextOffset, hasMore) = await AppServices.Api.GetDynamicVideosAsync(_offset, _selectedHostMid);
            foreach (var v in items) _items.Add(new VideoCardDisplay(v));
            _offset = nextOffset;
            _hasMore = hasMore;
            AppLog.Info("DynamicPage", $"Loaded dynamic feed hostMid={_selectedHostMid} items={items.Count} total={_items.Count}");
        }
        catch (Exception ex)
        {
            AppLog.Error("DynamicPage", "LoadFeedAsync failed", ex);
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
        finally
        {
            _loading = false;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => _ = LoadPortalAndFeedAsync();
    public void RefreshFromGamepad() => _ = LoadPortalAndFeedAsync();
    private void GoLogin_Click(object sender, RoutedEventArgs e) => App.MainWin?.NavigateToMine();

    private void VideoGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is VideoCardDisplay card)
        {
            _lastFocusedBvid = card.Source.Bvid;
            App.MainWin?.NavigateToPlayer(new PlayerNavigationArgs
            {
                Bvid = card.Source.Bvid,
                Aid = card.Source.Aid,
                Title = card.Source.Title
            });
        }
    }
}
