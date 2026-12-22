using System.Collections.ObjectModel;
using BiliVision.Models;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace BiliVision.Views;

public sealed partial class HomePage : Page, IRefreshablePage, IVideoCardHostPage
{
    private sealed class FeedState
    {
        public ObservableCollection<VideoCardDisplay> Items { get; } = [];
        public HashSet<string> SeenBvids { get; } = new(StringComparer.Ordinal);
        public int PageOrFreshIdx { get; set; } = 1;
        public int AutoFillCount { get; set; }
        public double SavedScrollOffset { get; set; }
        public string? LastFocusedBvid { get; set; }
    }

    private readonly FeedState _recommendState = new();
    private readonly FeedState _popularState = new();
    private bool _popularMode;
    private bool _loading;
    private ScrollViewer? _scrollViewer;

    private FeedState ActiveState => _popularMode ? _popularState : _recommendState;
    public bool IsPopularMode => _popularMode;
    public UiScaleService UiScale => UiScaleService.Current;

    public HomePage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        BiliVision.Controls.AdaptiveCardGrid.Attach(VideoGrid);
        VideoGrid.ItemsSource = ActiveState.Items;
        VideoGrid.Loaded += OnGridLoaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        bool nextPopular = e.Parameter is HomeModeArgs args ? args.PopularOnly : _popularMode;
        _popularMode = nextPopular;
        HeaderTitle.Text = _popularMode ? "综合热门" : "个性推荐";

        var state = ActiveState;
        if (!ReferenceEquals(VideoGrid.ItemsSource, state.Items))
            VideoGrid.ItemsSource = state.Items;

        if (state.Items.Count == 0)
        {
            _ = LoadInitialBatchesAsync();
        }
        else
        {
            VideoGridFocusHelper.RestoreFocus(
                this,
                VideoGrid,
                _scrollViewer,
                state.Items,
                state.SavedScrollOffset,
                state.LastFocusedBvid);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_scrollViewer is not null)
            ActiveState.SavedScrollOffset = _scrollViewer.VerticalOffset;
    }

    public void RecordFocusedCard(VideoCardDisplay card)
    {
        ActiveState.LastFocusedBvid = card.Source.Bvid;
    }

    private async Task LoadInitialBatchesAsync()
    {
        // Load first batch immediately for instant paint, then proactively load a second batch
        // so desktop/4K screens open with ~45+ recommended videos ready to scroll.
        await LoadBatchAsync(prependToTop: false);
        if (ActiveState.Items.Count < 42)
            await LoadBatchAsync(prependToTop: false);
    }

    public void RefreshFromGamepad()
    {
        ActiveState.AutoFillCount = 0;
        ActiveState.SavedScrollOffset = 0;
        _ = LoadBatchAsync(prependToTop: true);
    }

    private void OnGridLoaded(object sender, RoutedEventArgs e)
    {
        if (_scrollViewer is not null) return;
        _scrollViewer = FindScrollViewer(VideoGrid);
        if (_scrollViewer is not null)
        {
            _scrollViewer.ViewChanged += OnScrollViewChanged;
        }
    }

    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_scrollViewer is null || _loading) return;
        if (_scrollViewer.VerticalOffset >= _scrollViewer.ScrollableHeight - 400)
        {
            _ = LoadBatchAsync(prependToTop: false);
        }
    }

    private async Task LoadBatchAsync(bool prependToTop)
    {
        if (_loading) return;
        _loading = true;
        ErrorBar.IsOpen = false;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;

        try
        {
            var state = ActiveState;
            bool popular = _popularMode;
            int requestPage = popular && prependToTop ? 1 : state.PageOrFreshIdx;
            state.PageOrFreshIdx = popular && prependToTop ? 2 : state.PageOrFreshIdx + 1;

            var data = popular
                ? await AppServices.Api.GetPopularAsync(requestPage, 24)
                : await AppServices.Api.GetRecommendAsync(requestPage, 24);

            if (prependToTop)
            {
                if (popular)
                {
                    state.Items.Clear();
                    state.SeenBvids.Clear();
                    foreach (var v in data)
                    {
                        if (state.SeenBvids.Add(v.Bvid))
                            state.Items.Add(new VideoCardDisplay(v));
                    }
                }
                else
                {
                    // Bilibili App/Web style: new batch prepended to top, existing items stay below for continuous scrolling!
                    int insertPos = 0;
                    foreach (var v in data)
                    {
                        if (state.SeenBvids.Add(v.Bvid))
                        {
                            state.Items.Insert(insertPos++, new VideoCardDisplay(v));
                        }
                    }
                    // Cap list size so memory stays lean during long sessions
                    while (state.Items.Count > 240)
                    {
                        var removed = state.Items[^1];
                        state.Items.RemoveAt(state.Items.Count - 1);
                        state.SeenBvids.Remove(removed.Source.Bvid);
                    }
                }
                state.SavedScrollOffset = 0;
                _scrollViewer?.ChangeView(null, 0, null);
            }
            else
            {
                foreach (var v in data)
                {
                    if (state.SeenBvids.Add(v.Bvid))
                        state.Items.Add(new VideoCardDisplay(v));
                }
            }

            AppLog.Info("HomePage", $"Loaded batch popular={popular} prepend={prependToTop} count={data.Count} total={state.Items.Count}");
        }
        catch (Exception ex)
        {
            AppLog.Error("HomePage", "LoadBatchAsync failed", ex);
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
        finally
        {
            _loading = false;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }

        // On high-res 4K screens, 24 cards may not exceed viewport height; fetch one more batch so scrollbar is active
        if (!prependToTop && ActiveState.AutoFillCount < 2 && _scrollViewer is not null)
        {
            await Task.Delay(60);
            if (_scrollViewer.ScrollableHeight < 200 && !_loading)
            {
                ActiveState.AutoFillCount++;
                await LoadBatchAsync(prependToTop: false);
            }
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        ActiveState.AutoFillCount = 0;
        ActiveState.SavedScrollOffset = 0;
        _ = LoadBatchAsync(prependToTop: true);
    }

    private void VideoGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is VideoCardDisplay card)
        {
            ActiveState.LastFocusedBvid = card.Source.Bvid;
            App.MainWin?.NavigateToPlayer(new PlayerNavigationArgs
            {
                Bvid = card.Source.Bvid,
                Aid = card.Source.Aid,
                Cid = card.Source.Cid,
                Title = card.Source.Title
            });
        }
    }

    internal static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var found = FindScrollViewer(child);
            if (found is not null) return found;
        }
        return null;
    }
}
