using System.Collections.ObjectModel;
using BiliVision.Controls;
using BiliVision.Core.Models;
using BiliVision.Models;
using BiliVision.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
using Windows.UI;

namespace BiliVision.Views;

public sealed partial class SearchPage : Page, IVideoCardHostPage, IRefreshablePage, IGamepadSearchPage
{
    private readonly ObservableCollection<string> _suggestions = [];
    private readonly ObservableCollection<string> _history = [];
    private readonly ObservableCollection<SearchTrendingDisplay> _trending = [];
    private readonly ObservableCollection<VideoCardDisplay> _videoItems = [];
    private readonly ObservableCollection<SearchUserDisplay> _userItems = [];

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _suggestDebounceTimer;
    private CancellationTokenSource? _suggestCts;
    private CancellationTokenSource? _searchCts;

    private Button? _firstVirtualKeyBtn;
    private bool _showingResults;
    private bool _showingUsersTab;
    private bool _manualKeyboardOverride;
    private string? _lastProgrammaticText;
    private bool _trendingLoaded;
    private bool _loadingVideos;
    private bool _loadingUsers;
    private int _videoRequestId;
    private int _userRequestId;
    private bool _hasMoreVideos = true;
    private bool _hasMoreUsers = true;
    private int _videoPage = 1;
    private int _userPage = 1;
    private string _activeKeyword = string.Empty;
    private string _order = "totalrank";
    private SearchDefaultWord? _defaultWord;

    private ScrollViewer? _videoSv;
    private ScrollViewer? _userSv;
    private double _savedVideoScrollOffset;
    private string? _lastFocusedBvid;

    public UiScaleService UiScale => UiScaleService.Current;

    public SearchPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;

        SuggestionsList.ItemsSource = _suggestions;
        HistoryGrid.ItemsSource = _history;
        TrendingGrid.ItemsSource = _trending;
        VideoGrid.ItemsSource = _videoItems;
        UserGrid.ItemsSource = _userItems;

        AdaptiveCardGrid.Attach(VideoGrid);
        SmoothScrollHelper.Attach(DiscoveryScrollViewer);
        SmoothScrollHelper.Attach(UserGrid);

        BuildVirtualKeyboard();

        _suggestDebounceTimer = DispatcherQueue.CreateTimer();
        _suggestDebounceTimer.Interval = TimeSpan.FromMilliseconds(200);
        _suggestDebounceTimer.IsRepeating = false;
        _suggestDebounceTimer.Tick += (_, _) => _ = FetchSuggestionsAsync(SearchInputBox.Text);

        VideoGrid.Loaded += (_, _) =>
        {
            if (_videoSv is not null) return;
            _videoSv = HomePage.FindScrollViewer(VideoGrid);
            if (_videoSv is not null)
            {
                _videoSv.ViewChanged += (_, _) =>
                {
                    if (!_loadingVideos && _hasMoreVideos && _showingResults && !_showingUsersTab &&
                        _videoSv.VerticalOffset >= _videoSv.ScrollableHeight - 320)
                    {
                        _ = LoadVideosAsync(reset: false);
                    }
                };
            }
        };

        UserGrid.Loaded += (_, _) =>
        {
            if (_userSv is not null) return;
            _userSv = HomePage.FindScrollViewer(UserGrid);
            if (_userSv is not null)
            {
                _userSv.ViewChanged += (_, _) =>
                {
                    if (!_loadingUsers && _hasMoreUsers && _showingResults && _showingUsersTab &&
                        _userSv.VerticalOffset >= _userSv.ScrollableHeight - 240)
                    {
                        _ = LoadUsersAsync(reset: false);
                    }
                };
            }
        };

        UpdateResultTabVisuals();
    }

    private void BuildVirtualKeyboard()
    {
        const string keys = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        const int cols = 6;
        int rows = (keys.Length + cols - 1) / cols;

        VkKeysGrid.ColumnDefinitions.Clear();
        VkKeysGrid.RowDefinitions.Clear();
        for (int c = 0; c < cols; c++)
            VkKeysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        for (int r = 0; r < rows; r++)
            VkKeysGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });

        for (int i = 0; i < keys.Length; i++)
        {
            string ch = keys[i].ToString();
            var btn = new Button
            {
                Content = ch,
                Tag = ch,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8)
            };
            btn.Click += VirtualKey_Click;
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            VkKeysGrid.Children.Add(btn);
            if (i == 0)
                _firstVirtualKeyBtn = btn;
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (App.MainWin is not null)
            App.MainWin.InputModeChanged += OnWindowInputModeChanged;

        RefreshHistoryUi();
        if (!_trendingLoaded)
            _ = LoadDiscoveryDataAsync();

        if (e.Parameter is SearchNavigationArgs args &&
            !string.IsNullOrWhiteSpace(args.Keyword) &&
            (e.NavigationMode != NavigationMode.Back || !string.Equals(args.Keyword, _activeKeyword, StringComparison.Ordinal)))
        {
            ExecuteSearch(args.Keyword);
            return;
        }

        if (_showingResults)
        {
            if (!_showingUsersTab && _videoItems.Count > 0)
                VideoGridFocusHelper.RestoreFocus(this, VideoGrid, _videoSv, _videoItems, _savedVideoScrollOffset, _lastFocusedBvid);
            return;
        }

        bool isGamepad = App.MainWin?.IsGamepadMode == true;
        if (!_manualKeyboardOverride)
            SetVirtualKeyboardVisible(isGamepad);

        if (isGamepad)
            FocusSearchInputForGamepad();
        else
            FocusSearchInputForKeyboard();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (App.MainWin is not null)
            App.MainWin.InputModeChanged -= OnWindowInputModeChanged;
        if (_videoSv is not null)
            _savedVideoScrollOffset = _videoSv.VerticalOffset;
    }

    private void OnWindowInputModeChanged(bool isGamepad)
    {
        if (_manualKeyboardOverride || _showingResults) return;
        SetVirtualKeyboardVisible(isGamepad);
    }

    public void RecordFocusedCard(VideoCardDisplay card) => _lastFocusedBvid = card.Source.Bvid;

    public void RefreshFromGamepad()
    {
        if (_showingResults && !string.IsNullOrWhiteSpace(_activeKeyword))
        {
            if (_showingUsersTab)
                _ = LoadUsersAsync(reset: true);
            else
                _ = LoadVideosAsync(reset: true);
        }
        else
        {
            _ = LoadDiscoveryDataAsync(force: true);
        }
    }

    public bool TryHandleGamepadBack()
    {
        if (_showingResults)
        {
            ShowDiscoveryView(focusForGamepad: true);
            return true;
        }
        return false;
    }

    public bool TryHandleGamepadBackspace()
    {
        if (_showingResults || VirtualKeyboardPanel.Visibility != Visibility.Visible)
            return false;

        var xamlRoot = XamlRoot;
        if (xamlRoot is null) return false;
        if (FocusManager.GetFocusedElement(xamlRoot) is DependencyObject focused &&
            GamepadController.IsDescendantOf(focused, VirtualKeyboardPanel))
        {
            BackspaceInput();
            return true;
        }
        return false;
    }

    public void FocusSearchInputForGamepad()
    {
        ShowDiscoveryView(focusForGamepad: true);
    }

    public void FocusSearchInputForKeyboard()
    {
        if (_showingResults)
        {
            SearchInputBox.Focus(FocusState.Programmatic);
            SearchInputBox.SelectAll();
            return;
        }

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            SearchInputBox.Focus(FocusState.Programmatic);
            SearchInputBox.SelectionStart = SearchInputBox.Text.Length;
        });
    }

    private void ShowDiscoveryView(bool focusForGamepad)
    {
        _showingResults = false;
        ResultsRoot.Visibility = Visibility.Collapsed;
        DiscoveryRoot.Visibility = Visibility.Visible;
        BackToDiscoveryBtn.Visibility = Visibility.Collapsed;

        RefreshHistoryUi();
        if (!_trendingLoaded)
            _ = LoadDiscoveryDataAsync();

        if (focusForGamepad)
        {
            SetVirtualKeyboardVisible(true);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                (_firstVirtualKeyBtn as Control)?.Focus(FocusState.Keyboard);
            });
        }
        else if (!_manualKeyboardOverride)
        {
            SetVirtualKeyboardVisible(App.MainWin?.IsGamepadMode == true);
        }

        if (!string.IsNullOrWhiteSpace(SearchInputBox.Text))
            _ = FetchSuggestionsAsync(SearchInputBox.Text);
    }

    private void ShowResultsView()
    {
        _showingResults = true;
        DiscoveryRoot.Visibility = Visibility.Collapsed;
        ResultsRoot.Visibility = Visibility.Visible;
        BackToDiscoveryBtn.Visibility = Visibility.Visible;
    }

    private void SetVirtualKeyboardVisible(bool visible)
    {
        VirtualKeyboardPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ToggleKeyboardBtn.IsChecked = visible;
    }

    private async Task LoadDiscoveryDataAsync(bool force = false)
    {
        if (_trendingLoaded && !force) return;
        TrendingLoadingRing.IsActive = true;
        TrendingLoadingRing.Visibility = Visibility.Visible;
        try
        {
            var trendingTask = AppServices.Api.GetSearchTrendingAsync(16);
            var defaultTask = AppServices.Api.GetSearchDefaultWordAsync();
            await Task.WhenAll(trendingTask, defaultTask);

            var list = await trendingTask;
            _trending.Clear();
            foreach (var item in list)
                _trending.Add(new SearchTrendingDisplay(item));
            _trendingLoaded = _trending.Count > 0;

            _defaultWord = await defaultTask;
            if (_defaultWord is not null && !string.IsNullOrWhiteSpace(_defaultWord.ShowName))
                SearchInputBox.PlaceholderText = $"搜索视频、UP主、BV号（推荐：{_defaultWord.ShowName}）";
        }
        catch (Exception ex)
        {
            AppLog.Warn("SearchPage", $"LoadDiscoveryDataAsync failed: {ex.Message}");
        }
        finally
        {
            TrendingLoadingRing.IsActive = false;
            TrendingLoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshHistoryUi()
    {
        _history.Clear();
        var saved = AppServices.Settings.Current.SearchHistory;
        if (saved is not null)
        {
            foreach (var item in saved)
            {
                if (!string.IsNullOrWhiteSpace(item))
                    _history.Add(item);
            }
        }
        HistorySection.Visibility = _history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task FetchSuggestionsAsync(string? rawText)
    {
        string term = rawText?.Trim() ?? string.Empty;
        _suggestCts?.Cancel();

        if (string.IsNullOrWhiteSpace(term))
        {
            _suggestions.Clear();
            SuggestionsSection.Visibility = Visibility.Collapsed;
            return;
        }

        SuggestionsSection.Visibility = Visibility.Visible;
        SuggestLoadingRing.IsActive = true;
        SuggestLoadingRing.Visibility = Visibility.Visible;

        var cts = new CancellationTokenSource();
        _suggestCts = cts;
        try
        {
            var items = await AppServices.Api.GetSearchSuggestionsAsync(term, cts.Token);
            if (cts.IsCancellationRequested) return;

            _suggestions.Clear();
            if (items.Count == 0)
            {
                _suggestions.Add(term);
            }
            else
            {
                foreach (var s in items.Take(10))
                    _suggestions.Add(s);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!cts.IsCancellationRequested)
            {
                _suggestions.Clear();
                _suggestions.Add(term);
            }
        }
        finally
        {
            if (ReferenceEquals(_suggestCts, cts))
            {
                SuggestLoadingRing.IsActive = false;
                SuggestLoadingRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ExecuteSearch(string rawKeyword)
    {
        string keyword = rawKeyword?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(keyword) && _defaultWord is not null)
            keyword = _defaultWord.Keyword;
        if (string.IsNullOrWhiteSpace(keyword))
            return;

        // Direct BV number jump
        if (keyword.StartsWith("BV", StringComparison.OrdinalIgnoreCase) && keyword.Length >= 10 && !keyword.Contains(' '))
        {
            AppServices.Settings.AddSearchHistory(keyword);
            RefreshHistoryUi();
            App.MainWin?.NavigateToPlayer(new PlayerNavigationArgs { Bvid = keyword, Title = keyword });
            return;
        }

        AppLog.Info("SearchPage", $"ExecuteSearch keyword='{keyword}' tab={(_showingUsersTab ? "up" : "video")}");

        SetInputTextProgrammatically(keyword);

        _suggestDebounceTimer.Stop();
        _suggestCts?.Cancel();

        AppServices.Settings.AddSearchHistory(keyword);
        RefreshHistoryUi();

        _activeKeyword = keyword;
        _savedVideoScrollOffset = 0;
        _lastFocusedBvid = null;
        _videoItems.Clear();
        _userItems.Clear();
        _videoPage = 1;
        _userPage = 1;
        _hasMoreVideos = true;
        _hasMoreUsers = true;

        ShowResultsView();
        UpdateResultTabVisuals();
        ResultSummaryText.Text = $"关键词：{_activeKeyword}";

        if (_showingUsersTab)
            _ = LoadUsersAsync(reset: true);
        else
            _ = LoadVideosAsync(reset: true);
    }

    private void SetInputTextProgrammatically(string text)
    {
        if (!string.Equals(SearchInputBox.Text, text, StringComparison.Ordinal))
        {
            // WinUI 3 dispatches TextBox.TextChanged asynchronously, so remember the exact text
            // instead of toggling a transient bool flag that resets before TextChanged arrives.
            _lastProgrammaticText = text;
            SearchInputBox.Text = text;
        }
        SearchInputBox.SelectionStart = text.Length;
        ClearInputBtn.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadVideosAsync(bool reset)
    {
        if ((!reset && _loadingVideos) || string.IsNullOrWhiteSpace(_activeKeyword)) return;
        int reqId = ++_videoRequestId;
        _loadingVideos = true;
        ErrorBar.IsOpen = false;
        EmptyResultPanel.Visibility = Visibility.Collapsed;
        HeaderLoadingRing.IsActive = true;
        HeaderLoadingRing.Visibility = Visibility.Visible;

        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        try
        {
            if (reset)
            {
                _videoPage = 1;
                _hasMoreVideos = true;
                _videoItems.Clear();
            }

            var list = await AppServices.Api.SearchVideosAsync(_activeKeyword, _videoPage, _order, cts.Token);
            if (cts.IsCancellationRequested || reqId != _videoRequestId) return;

            foreach (var v in list)
                _videoItems.Add(new VideoCardDisplay(v));

            _hasMoreVideos = list.Count >= 10;
            _videoPage++;
            AppLog.Info("SearchPage", $"Loaded videos keyword='{_activeKeyword}' page={_videoPage - 1} count={list.Count} total={_videoItems.Count}");

            if (_videoItems.Count == 0 && !_showingUsersTab)
            {
                EmptyResultText.Text = $"没有找到与「{_activeKeyword}」相关的视频";
                EmptyResultPanel.Visibility = Visibility.Visible;
            }
            else if (reset && App.MainWin?.IsGamepadMode == true && !_showingUsersTab)
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (_videoItems.Count > 0 && VideoGrid.ContainerFromIndex(0) is Control firstCard)
                        firstCard.Focus(FocusState.Keyboard);
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn("SearchPage", $"LoadVideosAsync failed: {ex.Message}");
            if (reqId == _videoRequestId)
            {
                ErrorBar.Message = ex.Message;
                ErrorBar.IsOpen = true;
            }
        }
        finally
        {
            if (reqId == _videoRequestId)
            {
                _loadingVideos = false;
                HeaderLoadingRing.IsActive = false;
                HeaderLoadingRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async Task LoadUsersAsync(bool reset)
    {
        if ((!reset && _loadingUsers) || string.IsNullOrWhiteSpace(_activeKeyword)) return;
        int reqId = ++_userRequestId;
        _loadingUsers = true;
        ErrorBar.IsOpen = false;
        EmptyResultPanel.Visibility = Visibility.Collapsed;
        HeaderLoadingRing.IsActive = true;
        HeaderLoadingRing.Visibility = Visibility.Visible;

        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        try
        {
            if (reset)
            {
                _userPage = 1;
                _hasMoreUsers = true;
                _userItems.Clear();
            }

            var list = await AppServices.Api.SearchUsersAsync(_activeKeyword, _userPage, cts.Token);
            if (cts.IsCancellationRequested || reqId != _userRequestId) return;

            foreach (var u in list)
                _userItems.Add(new SearchUserDisplay(u));

            _hasMoreUsers = list.Count >= 10;
            _userPage++;
            AppLog.Info("SearchPage", $"Loaded users keyword='{_activeKeyword}' page={_userPage - 1} count={list.Count} total={_userItems.Count}");

            if (_userItems.Count == 0 && _showingUsersTab)
            {
                EmptyResultText.Text = $"没有找到名为「{_activeKeyword}」的 UP主";
                EmptyResultPanel.Visibility = Visibility.Visible;
            }
            else if (reset && App.MainWin?.IsGamepadMode == true && _showingUsersTab)
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (_userItems.Count > 0 && UserGrid.ContainerFromIndex(0) is Control firstUser)
                        firstUser.Focus(FocusState.Keyboard);
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn("SearchPage", $"LoadUsersAsync failed: {ex.Message}");
            if (reqId == _userRequestId)
            {
                ErrorBar.Message = ex.Message;
                ErrorBar.IsOpen = true;
            }
        }
        finally
        {
            if (reqId == _userRequestId)
            {
                _loadingUsers = false;
                HeaderLoadingRing.IsActive = false;
                HeaderLoadingRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void UpdateResultTabVisuals()
    {
        var pink = (Brush)Application.Current.Resources["BiliPinkBrush"];
        var transparent = new SolidColorBrush(Colors.Transparent);
        var white = new SolidColorBrush(Colors.White);
        var defaultFg = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

        VideoTabBtn.Background = !_showingUsersTab ? pink : transparent;
        VideoTabBtn.Foreground = !_showingUsersTab ? white : defaultFg;
        UpTabBtn.Background = _showingUsersTab ? pink : transparent;
        UpTabBtn.Foreground = _showingUsersTab ? white : defaultFg;

        VideoGrid.Visibility = !_showingUsersTab ? Visibility.Visible : Visibility.Collapsed;
        UserGrid.Visibility = _showingUsersTab ? Visibility.Visible : Visibility.Collapsed;
        OrderBox.Visibility = !_showingUsersTab ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AppendInputText(string text)
    {
        string next = (SearchInputBox.Text ?? string.Empty) + text;
        SetInputTextProgrammatically(next);

        if (_showingResults)
            ShowDiscoveryView(focusForGamepad: false);

        _suggestDebounceTimer.Stop();
        _suggestDebounceTimer.Start();
    }

    private void BackspaceInput()
    {
        string cur = SearchInputBox.Text ?? string.Empty;
        if (cur.Length == 0) return;

        string next = cur[..^1];
        SetInputTextProgrammatically(next);

        _suggestDebounceTimer.Stop();
        if (string.IsNullOrWhiteSpace(next))
        {
            _suggestCts?.Cancel();
            _suggestions.Clear();
            SuggestionsSection.Visibility = Visibility.Collapsed;
        }
        else
        {
            _suggestDebounceTimer.Start();
        }
    }

    private void ClearInput()
    {
        SetInputTextProgrammatically(string.Empty);

        _suggestDebounceTimer.Stop();
        _suggestCts?.Cancel();
        _suggestions.Clear();
        SuggestionsSection.Visibility = Visibility.Collapsed;
    }

    // -------------------------------------------------------------------------
    // UI Event Handlers
    // -------------------------------------------------------------------------

    private void SearchInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string text = SearchInputBox.Text ?? string.Empty;
        ClearInputBtn.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

        if (_lastProgrammaticText is not null && string.Equals(text, _lastProgrammaticText, StringComparison.Ordinal))
        {
            _lastProgrammaticText = null;
            return;
        }
        _lastProgrammaticText = null;

        if (_showingResults)
        {
            if (string.Equals(text.Trim(), _activeKeyword, StringComparison.Ordinal))
                return;
            ShowDiscoveryView(focusForGamepad: false);
        }

        _suggestDebounceTimer.Stop();
        if (string.IsNullOrWhiteSpace(text))
        {
            _suggestCts?.Cancel();
            _suggestions.Clear();
            SuggestionsSection.Visibility = Visibility.Collapsed;
        }
        else
        {
            _suggestDebounceTimer.Start();
        }
    }

    private void SearchInputBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ExecuteSearch(SearchInputBox.Text);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Down && !_showingResults && _suggestions.Count > 0)
        {
            if (SuggestionsList.ContainerFromIndex(0) is Control first)
            {
                first.Focus(FocusState.Keyboard);
                e.Handled = true;
            }
        }
        else if (e.Key == VirtualKey.Escape)
        {
            if (!string.IsNullOrEmpty(SearchInputBox.Text))
            {
                ClearInput();
                e.Handled = true;
            }
        }
    }

    private void SearchInputBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (!_showingResults && !string.IsNullOrWhiteSpace(SearchInputBox.Text) && _suggestions.Count == 0)
            _ = FetchSuggestionsAsync(SearchInputBox.Text);
    }

    private void ClearInputBtn_Click(object sender, RoutedEventArgs e)
    {
        ClearInput();
        if (_showingResults)
            ShowDiscoveryView(focusForGamepad: App.MainWin?.IsGamepadMode == true);
        if (App.MainWin?.IsGamepadMode != true)
            SearchInputBox.Focus(FocusState.Programmatic);
    }

    private void ToggleKeyboardBtn_Click(object sender, RoutedEventArgs e)
    {
        bool next = ToggleKeyboardBtn.IsChecked == true;
        _manualKeyboardOverride = true;
        if (_showingResults && next)
            ShowDiscoveryView(focusForGamepad: false);
        SetVirtualKeyboardVisible(next);
    }

    private void SearchSubmitBtn_Click(object sender, RoutedEventArgs e) => ExecuteSearch(SearchInputBox.Text);

    private void BackToDiscoveryBtn_Click(object sender, RoutedEventArgs e) =>
        ShowDiscoveryView(focusForGamepad: App.MainWin?.IsGamepadMode == true);

    private void VirtualKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string ch)
            AppendInputText(ch.ToLowerInvariant());
    }

    private void VkSpace_Click(object sender, RoutedEventArgs e) => AppendInputText(" ");

    private void VkBackspace_Click(object sender, RoutedEventArgs e) => BackspaceInput();

    private void VkClear_Click(object sender, RoutedEventArgs e) => ClearInput();

    private void SuggestionsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is string term)
            ExecuteSearch(term);
    }

    private void HistoryGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is string term)
            ExecuteSearch(term);
    }

    private void RemoveHistoryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string term)
        {
            AppServices.Settings.RemoveSearchHistory(term);
            RefreshHistoryUi();
        }
    }

    private void ClearHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Settings.ClearSearchHistory();
        RefreshHistoryUi();
    }

    private void RefreshTrendingBtn_Click(object sender, RoutedEventArgs e) => _ = LoadDiscoveryDataAsync(force: true);

    private void TrendingGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SearchTrendingDisplay item)
            ExecuteSearch(item.Keyword);
    }

    private void VideoTabBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_showingUsersTab) return;
        _showingUsersTab = false;
        EmptyResultPanel.Visibility = Visibility.Collapsed;
        UpdateResultTabVisuals();
        if (_videoItems.Count == 0 && !string.IsNullOrWhiteSpace(_activeKeyword))
            _ = LoadVideosAsync(reset: true);
    }

    private void UpTabBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_showingUsersTab) return;
        _showingUsersTab = true;
        EmptyResultPanel.Visibility = Visibility.Collapsed;
        UpdateResultTabVisuals();
        if (_userItems.Count == 0 && !string.IsNullOrWhiteSpace(_activeKeyword))
            _ = LoadUsersAsync(reset: true);
    }

    private void OrderBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OrderBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _order = tag;
            if (_showingResults && !_showingUsersTab && !string.IsNullOrWhiteSpace(_activeKeyword))
                _ = LoadVideosAsync(reset: true);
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
                Title = card.Source.Title
            });
        }
    }

    private void UserGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SearchUserDisplay user && user.Mid > 0)
        {
            App.MainWin?.NavigateToUpSpace(new UpSpaceNavigationArgs(user.Mid, user.Name, user.Source.FaceUrl));
        }
    }
}
