using System.Diagnostics;
using System.Numerics;
using BiliVision.Core.Models;
using BiliVision.Interop;
using BiliVision.Models;
using BiliVision.Player;
using BiliVision.Services;
using BiliVision.Views;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.UI;
using WinRT.Interop;

namespace BiliVision;

public sealed partial class MainWindow : Window
{
    private bool _isFullscreen;
    private int _shutdownInitiated;
    private readonly ManualResetEventSlim _shutdownCleanupDone = new(initialState: true);
    private bool _hintVisible = true;
    private bool _usingKeyboardMouse = true;
    private bool _gamepadConnected;
    private Windows.Foundation.Point _lastMousePos;
    private bool _hasMousePos;
    private readonly GamepadController _gamepad;
    private readonly DispatcherQueueTimer _hintAutoHideTimer;
    private readonly DispatcherQueueTimer _displayCheckTimer;
    private bool _sidebarFocusMode;
    private bool _syncingNavSelection;
    private WeakReference<Control>? _preSidebarFocus;

    public UiScaleService Scale => UiScaleService.Current;
    public nint Hwnd { get; }
    public bool IsGamepadMode => !_usingKeyboardMouse;
    public event Action<bool>? FullscreenChanged;
    public event Action<bool>? InputModeChanged;

    internal IGamepadPlayerTarget? ActivePlayerTarget => ContentFrame.Content as IGamepadPlayerTarget;
    internal DependencyObject? ActiveContentElement => ContentFrame.Content as DependencyObject;
    internal Frame ActiveContentFrame => ContentFrame;
    internal bool IsSidebarFocusMode => _sidebarFocusMode;

    public MainWindow()
    {
        InitializeComponent();
        Hwnd = WindowNative.GetWindowHandle(this);

        // Bind per-display profile immediately so initial layout uses this monitor's saved scale/danmaku/subtitle/HDR
        DisplayProfileService.Current.RefreshForWindow(Hwnd, force: true);

        AppWindow.Resize(new Windows.Graphics.SizeInt32(1340, 840));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "BiliVision.ico");
        if (File.Exists(icoPath))
            AppWindow.SetIcon(icoPath);
        string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "BiliVision.png");
        if (File.Exists(pngPath))
            AppLogoImage.Source = new BitmapImage(new Uri(pngPath)) { DecodePixelWidth = 44 };

        AppServices.UserChanged += OnUserChanged;
        UpdateUserPill(AppServices.CurrentUser);

        _hintAutoHideTimer = DispatcherQueue.CreateTimer();
        _hintAutoHideTimer.Interval = TimeSpan.FromSeconds(3.5);
        _hintAutoHideTimer.IsRepeating = false;
        _hintAutoHideTimer.Tick += (_, _) =>
        {
            if (ContentFrame.Content is PlayerPage)
                AnimateGamepadHint(false);
        };

        _displayCheckTimer = DispatcherQueue.CreateTimer();
        _displayCheckTimer.Interval = TimeSpan.FromMilliseconds(220);
        _displayCheckTimer.IsRepeating = false;
        _displayCheckTimer.Tick += (_, _) => DisplayProfileService.Current.RefreshForWindow(Hwnd);

        RootNav.SelectedItem = RootNav.MenuItems[0];
        RootNav.PaneClosed += (_, _) => _sidebarFocusMode = false;
        UiScaleService.Current.ScaleChanged += _ =>
        {
            if (!_isFullscreen && ContentFrame.Content is not PlayerPage)
                TitleBarRow.Height = new GridLength(Scale.TitleBarHeightPx);
        };

        _gamepad = new GamepadController(this);
        _gamepad.ConnectionChanged += connected =>
        {
            _gamepadConnected = connected;
            if (connected)
                SetInputMode(isKeyboardMouse: false);
            else
                UpdateHintPanelContent();
        };
        _gamepad.InputDetected += () => SetInputMode(isKeyboardMouse: false);

        // Detect keyboard & mouse activity anywhere in the window (including handled button clicks/scrolls)
        WindowRootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => SetInputMode(isKeyboardMouse: true)), handledEventsToo: true);
        WindowRootGrid.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => SetInputMode(isKeyboardMouse: true)), handledEventsToo: true);
        WindowRootGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(WindowRootGrid_PointerMoved), handledEventsToo: true);

        UpdateHintPanelContent();

        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        AppWindow.Destroying += OnAppWindowDestroying;
        Closed += OnWindowClosed;
        WindowCloseHook.Attach(
            Hwnd,
            EnsureShutdownStarted,
            onDisplayChanged: () => DispatcherQueue.TryEnqueue(ScheduleDisplayProfileCheck));
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange)
            ScheduleDisplayProfileCheck();
    }

    private void ScheduleDisplayProfileCheck()
    {
        if (Volatile.Read(ref _shutdownInitiated) != 0) return;
        _displayCheckTimer.Stop();
        _displayCheckTimer.Start();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        EnsureShutdownStarted("AppWindow.Closing");
    }

    private void OnAppWindowDestroying(AppWindow sender, object args)
    {
        EnsureShutdownStarted("AppWindow.Destroying");
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        EnsureShutdownStarted("Window.Closed");
    }

    private void EnsureShutdownStarted(string source)
    {
        if (Interlocked.Exchange(ref _shutdownInitiated, 1) != 0)
        {
            // Keep the window hidden if a duplicate close signal arrives while shutdown worker is finishing.
            try { AppWindow.Hide(); } catch { }
            WindowCloseHook.HideWindow(Hwnd);
            return;
        }

        AppLog.Info("MainWindow", $"Window closing via {source}, cleaning up resources...");
        _shutdownCleanupDone.Reset();

        // 1. Start an unconditional watchdog thread before any cleanup so a hung libmpv/WinUI teardown
        //    can never keep the process alive.
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(2500);
            AppLog.Warn("MainWindow", "Shutdown watchdog triggered; forcing process exit.");
            AppLog.Flush(100);
            try { Environment.Exit(0); } catch { }
            try { Process.GetCurrentProcess().Kill(); } catch { }
        })
        {
            IsBackground = true,
            Name = "BiliVision.ShutdownWatchdog"
        };
        watchdog.Start();

        // 2. Hide the window immediately so clicking X gives instant closure even if WinUI 3
        //    fails to destroy the HWND after AppWindow.Closing.
        try { AppWindow.Hide(); } catch { }
        WindowCloseHook.HideWindow(Hwnd);

        // 3. Fast, synchronous UI-thread cleanup: stop timers & gamepad, detach DXGI swapchain.
        MpvEngine? engineToDispose = null;
        try
        {
            _hintAutoHideTimer.Stop();
            _displayCheckTimer.Stop();
            _gamepad.Dispose();
            if (ContentFrame.Content is PlayerPage activePlayer)
                engineToDispose = activePlayer.DetachForWindowClose();
            DisplayInfo.SetKeepScreenOn(false);
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow", "Error during UI-thread close cleanup", ex);
        }

        // 4. Dispose libmpv off the UI thread (so Thread.Join never pumps STA messages inside WM_CLOSE),
        //    flush logs, request WinUI Application.Exit, and guarantee process termination.
        var shutdownThread = new Thread(() =>
        {
            try
            {
                engineToDispose?.Dispose();
            }
            catch (Exception ex)
            {
                AppLog.Error("MainWindow", "Error disposing MpvEngine during shutdown", ex);
            }
            finally
            {
                _shutdownCleanupDone.Set();
            }

            AppLog.Info("MainWindow", "Cleanup finished, exiting process.");
            AppLog.Flush(250);

            try
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { Application.Current?.Exit(); } catch { }
                });
            }
            catch { }

            Thread.Sleep(200);
            AppLog.Flush(100);
            Environment.Exit(0);
        })
        {
            IsBackground = true,
            Name = "BiliVision.ShutdownWorker"
        };
        shutdownThread.Start();
    }

    internal void WaitForShutdownCleanup(int timeoutMs = 1500)
    {
        try { _shutdownCleanupDone.Wait(timeoutMs); } catch { }
    }

    private void OnUserChanged(UserNavInfo user)
    {
        DispatcherQueue.TryEnqueue(() => UpdateUserPill(user));
    }

    private void UpdateUserPill(UserNavInfo user)
    {
        if (user.IsLogin)
        {
            UserNameText.Text = user.Uname;
            UserAvatar.DisplayName = user.Uname;
            if (!string.IsNullOrWhiteSpace(user.FaceUrl))
            {
                var bmp = new BitmapImage(new Uri(user.FaceUrl)) { DecodePixelWidth = 64 };
                UserAvatar.ProfilePicture = bmp;
            }
        }
        else
        {
            UserNameText.Text = "登录";
            UserAvatar.DisplayName = "B";
            UserAvatar.ProfilePicture = null;
        }
    }

    public void NavigateToPlayer(PlayerNavigationArgs args)
    {
        ExitSidebarFocusMode(restorePreviousFocus: false);
        ContentFrame.Navigate(typeof(PlayerPage), args);
    }

    public void NavigateToUpSpace(UpSpaceNavigationArgs args)
    {
        if (args.Mid <= 0) return;
        ExitSidebarFocusMode(restorePreviousFocus: false);
        ContentFrame.Navigate(typeof(UpSpacePage), args);
    }

    public void RecordCardFocusBeforeNavigation(VideoCardDisplay card)
    {
        if (ContentFrame.Content is IVideoCardHostPage host)
            host.RecordFocusedCard(card);
    }

    public void NavigateToSearch(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return;
        ExitSidebarFocusMode(restorePreviousFocus: false);
        string trimmed = keyword.Trim();
        if (trimmed.StartsWith("BV", StringComparison.OrdinalIgnoreCase) && trimmed.Length >= 10)
        {
            NavigateToPlayer(new PlayerNavigationArgs { Bvid = trimmed, Title = trimmed });
            return;
        }
        ContentFrame.Navigate(typeof(SearchPage), new SearchNavigationArgs(trimmed));
    }

    public void NavigateToMine() => NavigateToNavTag("mine");

    public void NavigateToNavTag(string tag)
    {
        var item = RootNav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag)
            ?? RootNav.FooterMenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item is null) return;

        if (ReferenceEquals(RootNav.SelectedItem, item))
        {
            NavigateToTagCore(tag);
        }
        else
        {
            RootNav.SelectedItem = item;
        }
    }

    public void StepNavTab(int delta)
    {
        ExitSidebarFocusMode(restorePreviousFocus: false);
        var all = GetSidebarNavItems();
        if (all.Count == 0) return;
        int idx = all.IndexOf(RootNav.SelectedItem as NavigationViewItem ?? all[0]);
        if (idx < 0) idx = 0;
        int next = (idx + delta + all.Count) % all.Count;
        RootNav.SelectedItem = all[next];
        FocusActivePageContentDeferred();
    }

    internal List<NavigationViewItem> GetSidebarNavItems() =>
        RootNav.MenuItems.OfType<NavigationViewItem>()
            .Concat(RootNav.FooterMenuItems.OfType<NavigationViewItem>())
            .ToList();

    internal void EnterSidebarFocusMode()
    {
        if (ContentFrame.Content is PlayerPage || !RootNav.IsPaneVisible) return;
        var xamlRoot = Content?.XamlRoot;
        if (xamlRoot is not null &&
            FocusManager.GetFocusedElement(xamlRoot) is Control focusedCtrl &&
            GamepadController.IsDescendantOf(focusedCtrl, ContentFrame))
        {
            _preSidebarFocus = new WeakReference<Control>(focusedCtrl);
        }

        _sidebarFocusMode = true;
        RootNav.IsPaneOpen = true;

        var target = RootNav.SelectedItem as NavigationViewItem ?? GetSidebarNavItems().FirstOrDefault();
        if (target is not null)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_sidebarFocusMode)
                    target.Focus(FocusState.Keyboard);
            });
        }
    }

    internal void ExitSidebarFocusMode(bool restorePreviousFocus = true)
    {
        bool wasOpen = _sidebarFocusMode || RootNav.IsPaneOpen;
        _sidebarFocusMode = false;
        if (RootNav.IsPaneOpen)
            RootNav.IsPaneOpen = false;

        if (!wasOpen || !restorePreviousFocus) return;

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_preSidebarFocus is not null &&
                _preSidebarFocus.TryGetTarget(out var prev) &&
                prev.IsLoaded)
            {
                prev.Focus(FocusState.Keyboard);
                return;
            }
            FocusActivePageContent();
        });
    }

    internal void ActivateSidebarNavItem(NavigationViewItem item)
    {
        _sidebarFocusMode = false;
        RootNav.IsPaneOpen = false;
        string? tag = item.Tag as string;
        if (ReferenceEquals(RootNav.SelectedItem, item))
        {
            // If ContentFrame drifted (e.g. via GoBack / PlayerPage / UpSpacePage), re-navigate to this tab
            if (!string.IsNullOrEmpty(tag) && !IsContentMatchingTag(tag))
            {
                NavigateToTagCore(tag);
                return;
            }
            // Already on this tab -> just return focus to content
            if (ContentFrame.Content is SearchPage sp)
                sp.FocusSearchInputForGamepad();
            else if (ContentFrame.Content is HomePage || ContentFrame.Content is UpSpacePage)
                FocusActivePageContentDeferred();
            else
                FocusActivePageContent();
            return;
        }
        RootNav.SelectedItem = item;
        FocusActivePageContentDeferred();
    }

    internal void FocusActivePageContent()
    {
        if (ContentFrame.Content is not DependencyObject pageRoot) return;
        if (FocusManager.FindFirstFocusableElement(pageRoot) is UIElement first)
            first.Focus(FocusState.Keyboard);
    }

    private void FocusActivePageContentDeferred()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_sidebarFocusMode && ContentFrame.Content is not PlayerPage)
                FocusActivePageContent();
        });
    }

    public void OpenSearchPage(bool fromGamepad = false)
    {
        ExitSidebarFocusMode(restorePreviousFocus: false);
        if (ContentFrame.Content is not SearchPage)
            NavigateToNavTag("search");

        if (ContentFrame.Content is SearchPage sp)
        {
            if (fromGamepad)
                sp.FocusSearchInputForGamepad();
            else
                sp.FocusSearchInputForKeyboard();
        }
    }

    public void ToggleMaximize()
    {
        if (_isFullscreen)
        {
            SetFullscreen(false);
            return;
        }
        bool nowMax = XInputInterop.ToggleWindowMaximize(Hwnd);
        AppLog.Info("MainWindow", $"ToggleMaximize -> maximized={nowMax}");
    }

    public void RefreshActivePage()
    {
        if (ContentFrame.Content is IRefreshablePage refreshable)
            refreshable.RefreshFromGamepad();
    }

    public void GoBack()
    {
        if (_isFullscreen)
        {
            SetFullscreen(false);
            return;
        }
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
        }
    }

    public void UpdateWindowChrome(bool onPlayer)
    {
        // Configure vertical input hint card context regardless of fullscreen state:
        // - Browse pages (windowed or fullscreen): always visible at bottom-right.
        // - Player page (windowed or fullscreen): auto-hides after 3.5s idle, wakes on mouse/key/gamepad.
        UpdateHintPanelContent();
        if (onPlayer)
        {
            GamepadHintBar.Margin = new Thickness(0, 0, 18, 112);
            PulsePlayerGamepadHint();
        }
        else
        {
            _hintAutoHideTimer.Stop();
            GamepadHintBar.Margin = new Thickness(0, 0, 18, 18);
            AnimateGamepadHint(true);
        }

        if (!onPlayer)
            SetTitleFormatBadge(null);

        if (_isFullscreen)
        {
            TitleBarRow.Height = new GridLength(0);
            AppTitleBar.Visibility = Visibility.Collapsed;
            RootNav.IsPaneVisible = false;
            return;
        }

        if (onPlayer)
        {
            // Keep a sleek 36px dark header bar so native Windows caption buttons (_, [], X)
            // never float on top of PlayerPage or SidePanel UI elements.
            TitleBarRow.Height = new GridLength(36);
            AppTitleBar.Visibility = Visibility.Visible;
            AppTitleBar.RequestedTheme = ElementTheme.Dark;
            AppTitleBar.Background = new SolidColorBrush(Color.FromArgb(255, 16, 16, 20));
            UserPillBtn.Visibility = Visibility.Collapsed;
            RootNav.IsPaneVisible = false;
            AppWindow.TitleBar.ButtonForegroundColor = Colors.White;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = Color.FromArgb(180, 255, 255, 255);
        }
        else
        {
            TitleBarRow.Height = new GridLength(Scale.TitleBarHeightPx);
            AppTitleBar.Visibility = Visibility.Visible;
            AppTitleBar.RequestedTheme = ElementTheme.Default;
            AppTitleBar.Background = new SolidColorBrush(Colors.Transparent);
            UserPillBtn.Visibility = Visibility.Visible;
            RootNav.IsPaneVisible = true;
            AppWindow.TitleBar.ButtonForegroundColor = null;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = null;
        }
    }

    public void SetTitleFormatBadge(string? formatTag)
    {
        if (string.IsNullOrWhiteSpace(formatTag))
        {
            TitleFormatBadgeText.Text = "HDR · DV";
            TitleFormatBadge.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFB, 0x72, 0x99));
            TitleFormatBadgeText.Foreground = (Brush)Application.Current.Resources["BiliPinkBrush"];
            return;
        }

        TitleFormatBadgeText.Text = formatTag;
        switch (formatTag.ToUpperInvariant())
        {
            case "DV":
                TitleFormatBadge.Background = new SolidColorBrush(Color.FromArgb(0x44, 0xA8, 0x55, 0xF7));
                TitleFormatBadgeText.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xE9, 0xD5, 0xFF));
                break;
            case "HDR10":
                TitleFormatBadge.Background = new SolidColorBrush(Color.FromArgb(0x44, 0xF5, 0x9E, 0x0B));
                TitleFormatBadgeText.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFD, 0xE6, 0x8A));
                break;
            case "HLG":
                TitleFormatBadge.Background = new SolidColorBrush(Color.FromArgb(0x44, 0x14, 0xB8, 0xA6));
                TitleFormatBadgeText.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x99, 0xF6, 0xE4));
                break;
            case "LIVE":
                TitleFormatBadge.Background = new SolidColorBrush(Color.FromArgb(0x44, 0xFB, 0x72, 0x99));
                TitleFormatBadgeText.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xA6, 0xC1));
                break;
            default: // SDR
                TitleFormatBadge.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
                TitleFormatBadgeText.Foreground = new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF));
                break;
        }
    }

    public void SetPlayerOverlayHintVisible(bool visible)
    {
        if (ContentFrame.Content is not PlayerPage) return;
        if (visible)
        {
            _hintAutoHideTimer.Start();
            AnimateGamepadHint(true);
        }
        else
        {
            _hintAutoHideTimer.Stop();
            AnimateGamepadHint(false);
        }
    }

    public void PulsePlayerGamepadHint()
    {
        if (ContentFrame.Content is not PlayerPage) return;
        AnimateGamepadHint(true);
        _hintAutoHideTimer.Start();
    }

    private void AnimateGamepadHint(bool visible)
    {
        if (visible && ContentFrame.Content is PlayerPage { CapturingHdr: true }) return;
        if (visible)
        {
            bool wasHidden = !_hintVisible || GamepadHintBar.Visibility != Visibility.Visible;
            _hintVisible = true;
            GamepadHintBar.Visibility = Visibility.Visible;
            if (wasHidden)
            {
                var vis = ElementCompositionPreview.GetElementVisual(GamepadHintBar);
                var comp = vis.Compositor;
                var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
                var anim = comp.CreateScalarKeyFrameAnimation();
                anim.InsertKeyFrame(0f, vis.Opacity);
                anim.InsertKeyFrame(1f, 1f, ease);
                anim.Duration = TimeSpan.FromMilliseconds(160);
                vis.StartAnimation("Opacity", anim);
            }
        }
        else
        {
            if (!_hintVisible) return;
            _hintVisible = false;
            var vis = ElementCompositionPreview.GetElementVisual(GamepadHintBar);
            var comp = vis.Compositor;
            var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
            var anim = comp.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(1f, 0f);
            anim.Duration = TimeSpan.FromMilliseconds(180);
            vis.StartAnimation("Opacity", anim);
            batch.Completed += (_, _) =>
            {
                batch.Dispose();
                if (!_hintVisible)
                    GamepadHintBar.Visibility = Visibility.Collapsed;
            };
            batch.End();
        }
    }

    public void SetFullscreen(bool fullscreen)
    {
        if (_isFullscreen == fullscreen) return;
        _isFullscreen = fullscreen;
        bool onPlayer = ContentFrame.Content is PlayerPage;
        if (fullscreen)
        {
            // Hide chrome and SidePanel BEFORE switching presenter so video resizes once cleanly
            UpdateWindowChrome(onPlayer);
            FullscreenChanged?.Invoke(true);
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (AppWindow.Presenter is OverlappedPresenter overlapped)
                overlapped.SetBorderAndTitleBar(true, true);
            UpdateWindowChrome(onPlayer);
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            FullscreenChanged?.Invoke(false);
        }
    }

    public bool IsFullscreen => _isFullscreen;

    public void ToggleFullscreen() => SetFullscreen(!_isFullscreen);

    private void RootNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_syncingNavSelection) return;
        if (args.SelectedItemContainer is not NavigationViewItem item) return;
        if (item.Tag is string tag)
            NavigateToTagCore(tag);
    }

    private void RootNav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            // SelectionChanged does not fire when re-clicking an already-selected item
            if (ReferenceEquals(RootNav.SelectedItem, item))
            {
                if (!IsContentMatchingTag(tag))
                    NavigateToTagCore(tag);
                else if (ContentFrame.Content is SearchPage sp)
                    sp.FocusSearchInputForKeyboard();
            }
        }
    }

    private bool IsContentMatchingTag(string tag) => tag switch
    {
        "recommend" => ContentFrame.Content is HomePage h1 && !h1.IsPopularMode,
        "popular" => ContentFrame.Content is HomePage h2 && h2.IsPopularMode,
        "search" => ContentFrame.Content is SearchPage,
        "category" => ContentFrame.Content is CategoryPage,
        "dynamic" => ContentFrame.Content is DynamicPage,
        "live" => ContentFrame.Content is LivePage,
        "mine" => ContentFrame.Content is MinePage,
        "settings" => ContentFrame.Content is SettingsPage,
        _ => false
    };

    private void NavigateToTagCore(string tag)
    {
        switch (tag)
        {
            case "recommend":
                ContentFrame.Navigate(typeof(HomePage), new HomeModeArgs(false));
                break;
            case "search":
                ContentFrame.Navigate(typeof(SearchPage));
                break;
            case "popular":
                ContentFrame.Navigate(typeof(HomePage), new HomeModeArgs(true));
                break;
            case "category":
                ContentFrame.Navigate(typeof(CategoryPage));
                break;
            case "dynamic":
                ContentFrame.Navigate(typeof(DynamicPage));
                break;
            case "live":
                ContentFrame.Navigate(typeof(LivePage));
                break;
            case "mine":
                ContentFrame.Navigate(typeof(MinePage));
                break;
            case "settings":
                ContentFrame.Navigate(typeof(SettingsPage));
                break;
        }
    }

    private void SyncSidebarSelectionForPage(object? content)
    {
        string? tag = content switch
        {
            HomePage hp => hp.IsPopularMode ? "popular" : "recommend",
            SearchPage => "search",
            CategoryPage => "category",
            DynamicPage => "dynamic",
            LivePage => "live",
            MinePage => "mine",
            SettingsPage => "settings",
            _ => null
        };
        if (tag is null) return;

        var target = RootNav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag)
            ?? RootNav.FooterMenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (target is null || ReferenceEquals(RootNav.SelectedItem, target)) return;

        _syncingNavSelection = true;
        try { RootNav.SelectedItem = target; }
        finally { _syncingNavSelection = false; }
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        BackBtn.Visibility = ContentFrame.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        bool onPlayer = e.Content is PlayerPage;
        SyncSidebarSelectionForPage(e.Content);
        UpdateWindowChrome(onPlayer);
    }

    private void BackBtn_Click(object sender, RoutedEventArgs e) => GoBack();

    private void UserPillBtn_Click(object sender, RoutedEventArgs e)
    {
        NavigateToMine();
    }

    private void WindowRootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pos = e.GetCurrentPoint(WindowRootGrid).Position;
        if (!_hasMousePos)
        {
            _lastMousePos = pos;
            _hasMousePos = true;
            return;
        }
        double dx = pos.X - _lastMousePos.X;
        double dy = pos.Y - _lastMousePos.Y;
        if (dx * dx + dy * dy >= 100) // >= 10px intentional movement
        {
            _lastMousePos = pos;
            SetInputMode(isKeyboardMouse: true);
        }
    }

    private void SetInputMode(bool isKeyboardMouse)
    {
        bool changed = _usingKeyboardMouse != isKeyboardMouse;
        _usingKeyboardMouse = isKeyboardMouse;
        if (changed)
        {
            UpdateHintPanelContent();
            InputModeChanged?.Invoke(!isKeyboardMouse);
        }
        if (ContentFrame.Content is PlayerPage)
            PulsePlayerGamepadHint();
    }

    private void UpdateHintPanelContent()
    {
        bool onPlayer = ContentFrame.Content is PlayerPage;
        bool kb = _usingKeyboardMouse;

        BrowseGamepadHints.Visibility = !onPlayer && !kb ? Visibility.Visible : Visibility.Collapsed;
        PlayerGamepadHints.Visibility = onPlayer && !kb ? Visibility.Visible : Visibility.Collapsed;
        BrowseKeyboardHints.Visibility = !onPlayer && kb ? Visibility.Visible : Visibility.Collapsed;
        PlayerKeyboardHints.Visibility = onPlayer && kb ? Visibility.Visible : Visibility.Collapsed;

        if (kb)
        {
            GamepadStatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
            InputModeIcon.Glyph = "\uE765";
            InputModeLabel.Text = "键鼠";
        }
        else
        {
            GamepadStatusDot.Fill = new SolidColorBrush(
                _gamepadConnected ? Color.FromArgb(255, 46, 204, 113) : Color.FromArgb(102, 255, 255, 255));
            InputModeIcon.Glyph = "\uE7FC";
            InputModeLabel.Text = "手柄";
        }
    }

    private void WindowRootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        SetInputMode(isKeyboardMouse: true);

        var xamlRoot = Content?.XamlRoot;
        if (xamlRoot is null) return;

        // If a popup/flyout/dropdown is open, let WinUI handle Escape/Space/Arrows inside it
        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot);
        foreach (var p in popups)
        {
            if (p.Child is not null && p.Child is not ToolTip)
                return;
        }

        // Escape always exits fullscreen first (regardless of which element has focus)
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            if (_isFullscreen)
            {
                SetFullscreen(false);
                e.Handled = true;
                return;
            }
            if (ContentFrame.Content is PlayerPage playerEsc && playerEsc.TryCloseCommentsDrawer())
            {
                e.Handled = true;
                return;
            }
            return;
        }

        if (ContentFrame.Content is not PlayerPage player)
        {
            if (e.Key == Windows.System.VirtualKey.K &&
                Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
            {
                OpenSearchPage(fromGamepad: false);
                e.Handled = true;
                return;
            }
            if (e.Key == Windows.System.VirtualKey.F5)
            {
                RefreshActivePage();
                e.Handled = true;
            }
            return;
        }

        // Do not hijack Space / letter shortcuts while typing in a text input
        var focused = FocusManager.GetFocusedElement(xamlRoot);
        if (focused is TextBox or AutoSuggestBox or PasswordBox or RichEditBox)
            return;

        if (player.HandleGlobalKeyDown(e.Key, focused as DependencyObject))
            e.Handled = true;
    }
}
