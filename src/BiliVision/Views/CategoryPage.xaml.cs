using System.Collections.ObjectModel;
using BiliVision.Core.Models;
using BiliVision.Models;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace BiliVision.Views;

public sealed partial class CategoryPage : Page, IRefreshablePage, IVideoCardHostPage
{
    private readonly ObservableCollection<BiliZone> _zones = new(BiliZone.All);
    private readonly ObservableCollection<VideoCardDisplay> _items = [];
    private readonly HashSet<string> _seenBvids = new(StringComparer.Ordinal);
    private int _currentTid = 1;
    private int _page = 1;
    private bool _loading;
    private bool _initializing = true;
    private ScrollViewer? _sv;
    private double _savedScrollOffset;
    private string? _lastFocusedBvid;

    public CategoryPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        BiliVision.Controls.AdaptiveCardGrid.Attach(VideoGrid);
        VideoGrid.ItemsSource = _items;
        ZoneStrip.ItemsSource = _zones;
        ZoneStrip.SelectedIndex = 0;
        _initializing = false;

        VideoGrid.Loaded += (_, _) =>
        {
            if (_sv is not null) return;
            _sv = HomePage.FindScrollViewer(VideoGrid);
            if (_sv is not null)
            {
                _sv.ViewChanged += (_, _) =>
                {
                    if (!_loading && _sv.VerticalOffset >= _sv.ScrollableHeight - 350)
                        _ = LoadAsync(reset: false);
                };
            }
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (_items.Count == 0)
            _ = LoadAsync(reset: true);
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

    private void ZoneStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (ZoneStrip.SelectedItem is BiliZone zone)
        {
            _currentTid = zone.Tid;
            _ = LoadAsync(reset: true);
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(reset: true);
    public void RefreshFromGamepad() => _ = LoadAsync(reset: true);

    private async Task LoadAsync(bool reset)
    {
        if (_loading) return;
        _loading = true;
        ErrorBar.IsOpen = false;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        try
        {
            if (reset)
            {
                _page = 1;
                _items.Clear();
                _seenBvids.Clear();
            }

            var list = await AppServices.Api.GetRegionVideosAsync(_currentTid, _page, 24);
            int added = 0;
            foreach (var item in list)
            {
                if (_seenBvids.Add(item.Bvid))
                {
                    _items.Add(new VideoCardDisplay(item));
                    added++;
                }
            }
            _page++;
            AppLog.Info("CategoryPage", $"Loaded rid={_currentTid} page={_page - 1} added={added} total={_items.Count}");
        }
        catch (Exception ex)
        {
            AppLog.Error("CategoryPage", $"LoadAsync(rid={_currentTid}) failed", ex);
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
                Title = card.Source.Title
            });
        }
    }
}
