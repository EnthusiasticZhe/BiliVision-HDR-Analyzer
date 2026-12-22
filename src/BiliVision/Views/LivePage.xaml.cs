using System.Collections.ObjectModel;
using BiliVision.Models;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace BiliVision.Views;

public sealed partial class LivePage : Page, IRefreshablePage
{
    private readonly ObservableCollection<LiveRoomDisplay> _items = [];
    private int _page = 1;
    private bool _loading;
    private ScrollViewer? _sv;

    public LivePage()
    {
        InitializeComponent();
        BiliVision.Controls.AdaptiveCardGrid.Attach(LiveGrid, extraHeight: 94);
        LiveGrid.ItemsSource = _items;
        LiveGrid.Loaded += (_, _) =>
        {
            if (_sv is not null) return;
            _sv = HomePage.FindScrollViewer(LiveGrid);
            if (_sv is not null)
                _sv.ViewChanged += (_, _) =>
                {
                    if (!_loading && _sv.VerticalOffset >= _sv.ScrollableHeight - 300)
                        _ = LoadAsync(reset: false);
                };
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = LoadAsync(reset: true);
    }

    private async Task LoadAsync(bool reset)
    {
        if (_loading) return;
        _loading = true;
        ErrorBar.IsOpen = false;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        try
        {
            if (reset) { _page = 1; _items.Clear(); }
            var list = await AppServices.Api.GetLiveRecommendAsync(_page);
            foreach (var r in list) _items.Add(new LiveRoomDisplay(r));
            _page++;
        }
        catch (Exception ex)
        {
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

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(reset: true);
    public void RefreshFromGamepad() => _ = LoadAsync(reset: true);

    private void LiveGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LiveRoomDisplay room)
        {
            App.MainWin?.NavigateToPlayer(new PlayerNavigationArgs
            {
                IsLive = true,
                LiveRoomId = room.Source.RoomId,
                LiveStreamer = room.Source.Uname,
                Title = room.Source.Title
            });
        }
    }
}
