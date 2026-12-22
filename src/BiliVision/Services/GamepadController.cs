using System.Diagnostics;
using BiliVision.Interop;
using BiliVision.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BiliVision.Services;

public enum GamepadPlayerAction
{
    PlayPause,
    BackOrExitFullscreen,
    SeekBackwardSmall,
    SeekForwardSmall,
    SeekBackwardLarge,
    SeekForwardLarge,
    VolumeUp,
    VolumeDown,
    ToggleDanmaku,
    ToggleFullscreen,
    PrevOrSpeedDown,
    NextOrSpeedUp,
    ToggleHud,
    ToggleOsc
}

public interface IGamepadPlayerTarget
{
    void HandleGamepadAction(GamepadPlayerAction action);
    void ShowTransientToast(string text);

    /// <summary>True while the player OSC is opened via the gamepad Menu button and the D-pad moves focus.</summary>
    bool IsGamepadMenuActive { get; }
    void SetGamepadMenuActive(bool active);
    /// <summary>Keeps the OSC visible while the user navigates it with the gamepad.</summary>
    void KeepGamepadMenuAlive();
    /// <summary>Closes any open player flyout (quality / audio / style menus). Returns true if one was open.</summary>
    bool TryCloseFlyouts();

    /// <summary>True while browsing the comments/info side panel via the gamepad View button.</summary>
    bool IsGamepadPanelActive { get; }
    void ToggleGamepadCommentsPanel();
    void CloseGamepadCommentsPanel();
    void SwitchGamepadPanelTab(int delta);
    void JumpGamepadOscSection(int delta);
    void ScrollActiveSidePanel(double deltaY);
    DependencyObject? GetActiveGamepadScope();
}

public interface IRefreshablePage
{
    void RefreshFromGamepad();
}

/// <summary>
/// Polls Xbox / XInput controllers at 60Hz when BiliVision is the foreground window,
/// providing seamless couch navigation on browse pages and full media control in PlayerPage.
/// </summary>
public interface IGamepadSearchPage
{
    bool TryHandleGamepadBack();
    bool TryHandleGamepadBackspace();
    void FocusSearchInputForGamepad();
}

public sealed class GamepadController : IDisposable
{
    private const short LeftDeadzone = 8600;
    private const short RightDeadzone = 8600;
    private const byte TriggerThreshold = 140;
    private const double InitialRepeatMs = 360.0;
    private const double RepeatIntervalMs = 115.0;
    private const int IdlePollIntervalMs = 1000;
    private const int ActivePollIntervalMs = 16;

    private readonly MainWindow _window;
    private readonly DispatcherQueueTimer _timer;

    private bool _connected;
    private uint _activeSlot;
    private XInputButtons _prevButtons;
    private bool _prevLt;
    private bool _prevRt;
    private Direction _prevDir;
    private double _nextDirRepeatAtMs;
    private double _nextVolRepeatAtMs;
    private bool _disposed;

    private enum Direction { None, Up, Down, Left, Right }

    public event Action<bool>? ConnectionChanged;
    public event Action? InputDetected;

    public GamepadController(MainWindow window)
    {
        _window = window;
        _timer = window.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(IdlePollIntervalMs);
        _timer.IsRepeating = true;
        _timer.Tick += OnPollTick;
        _timer.Start();
    }

    private void OnPollTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed) return;
        // Any exception escaping a DispatcherQueueTimer callback is a fail-fast (0xc000027b) in WinUI 3,
        // so gamepad handling must never throw back into the dispatcher.
        try
        {
            PollOnce();
        }
        catch (Exception ex)
        {
            AppLog.Error("Gamepad", "Poll tick failed", ex);
            ResetStateKeepButtons();
        }
    }

    private void PollOnce()
    {
        XInputState state;
        uint slot = _activeSlot;
        bool hasPad = _connected
            ? (XInputInterop.TryGetState(_activeSlot, out state) || XInputInterop.TryGetFirstConnectedState(out state, out slot))
            : XInputInterop.TryGetFirstConnectedState(out state, out slot);

        if (hasPad != _connected)
        {
            _connected = hasPad;
            _activeSlot = slot;
            _timer.Interval = TimeSpan.FromMilliseconds(hasPad ? ActivePollIntervalMs : IdlePollIntervalMs);
            AppLog.Info("Gamepad", hasPad ? $"Xbox/XInput controller connected on slot {slot}" : "Controller disconnected");
            ConnectionChanged?.Invoke(hasPad);
            if (hasPad && _window.ActivePlayerTarget is { } pt)
                pt.ShowTransientToast("🎮 Xbox 手柄已连接");
            ResetState();
        }
        else if (hasPad)
        {
            _activeSlot = slot;
        }
        if (!hasPad) return;

        if (!XInputInterop.IsWindowForeground(_window.Hwnd))
        {
            ResetState();
            return;
        }

        double nowMs = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
        var gp = state.Gamepad;
        var buttons = (XInputButtons)gp.Buttons;
        var pressed = buttons & ~_prevButtons;

        bool lt = gp.LeftTrigger >= TriggerThreshold;
        bool rt = gp.RightTrigger >= TriggerThreshold;
        bool ltPressed = lt && !_prevLt;
        bool rtPressed = rt && !_prevRt;

        Direction dir = ReadDirection(buttons, gp.ThumbLX, gp.ThumbLY);
        bool dirTriggered = false;
        if (dir == Direction.None)
        {
            _prevDir = Direction.None;
            _nextDirRepeatAtMs = 0;
        }
        else if (dir != _prevDir)
        {
            _prevDir = dir;
            _nextDirRepeatAtMs = nowMs + InitialRepeatMs;
            dirTriggered = true;
        }
        else if (nowMs >= _nextDirRepeatAtMs)
        {
            _nextDirRepeatAtMs = nowMs + RepeatIntervalMs;
            dirTriggered = true;
        }

        if (pressed != XInputButtons.None || ltPressed || rtPressed || dirTriggered || Math.Abs(gp.ThumbRY) > RightDeadzone)
            InputDetected?.Invoke();

        if (_window.ActivePlayerTarget is { } player)
        {
            DispatchPlayerInput(player, pressed, ltPressed, rtPressed, dir, dirTriggered, gp.ThumbRY, nowMs);
        }
        else
        {
            DispatchBrowseInput(pressed, ltPressed, rtPressed, dir, dirTriggered, gp.ThumbRY);
        }

        _prevButtons = buttons;
        _prevLt = lt;
        _prevRt = rt;
    }

    private void DispatchPlayerInput(
        IGamepadPlayerTarget player,
        XInputButtons pressed,
        bool ltPressed,
        bool rtPressed,
        Direction dir,
        bool dirTriggered,
        short rightY,
        double nowMs)
    {
        var xamlRoot = _window.Content?.XamlRoot;
        bool popupOpen = xamlRoot is not null && FindActivePopup(xamlRoot) is not null;

        if (pressed.HasFlag(XInputButtons.Start))
        {
            if (popupOpen) player.TryCloseFlyouts();
            if (player.IsGamepadPanelActive) player.CloseGamepadCommentsPanel();
            player.SetGamepadMenuActive(!player.IsGamepadMenuActive);
            return;
        }

        if (pressed.HasFlag(XInputButtons.Back))
        {
            if (popupOpen) player.TryCloseFlyouts();
            if (player.IsGamepadMenuActive) player.SetGamepadMenuActive(false);
            player.ToggleGamepadCommentsPanel();
            return;
        }

        // Comments / Info side panel browsing mode (opened via View button)
        if (player.IsGamepadPanelActive && !popupOpen && xamlRoot is not null)
        {
            if (pressed.HasFlag(XInputButtons.B))
            {
                player.CloseGamepadCommentsPanel();
                return;
            }
            if (pressed.HasFlag(XInputButtons.LeftShoulder))
            {
                player.SwitchGamepadPanelTab(-1);
                return;
            }
            if (pressed.HasFlag(XInputButtons.RightShoulder))
            {
                player.SwitchGamepadPanelTab(+1);
                return;
            }
            if (dirTriggered)
                NavigateFocus(xamlRoot, dir, player.GetActiveGamepadScope());
            if (pressed.HasFlag(XInputButtons.A))
                ActivateFocusedElement(xamlRoot);
            if (pressed.HasFlag(XInputButtons.X))
                player.HandleGamepadAction(GamepadPlayerAction.ToggleDanmaku);
            if (pressed.HasFlag(XInputButtons.Y))
                player.HandleGamepadAction(GamepadPlayerAction.ToggleFullscreen);
            if (ltPressed)
                player.HandleGamepadAction(GamepadPlayerAction.SeekBackwardLarge);
            if (rtPressed)
                player.HandleGamepadAction(GamepadPlayerAction.SeekForwardLarge);
            if (Math.Abs(rightY) > RightDeadzone)
            {
                float norm = (Math.Abs(rightY) - RightDeadzone) / (float)(32767 - RightDeadzone);
                double deltaY = -Math.Sign(rightY) * norm * norm * 24.0;
                player.ScrollActiveSidePanel(deltaY);
            }
            return;
        }

        // Menu mode (or any flyout open): D-pad moves focus across the OSC / flyout, LB/RB jumps sections, A activates, B closes.
        if ((player.IsGamepadMenuActive || popupOpen) && xamlRoot is not null)
        {
            player.KeepGamepadMenuAlive();
            if (pressed.HasFlag(XInputButtons.B))
            {
                if (popupOpen)
                {
                    if (!CloseFocusedComboDropDown(xamlRoot) && !player.TryCloseFlyouts())
                        CloseActivePopup(xamlRoot);
                }
                else
                {
                    player.SetGamepadMenuActive(false);
                }
                return;
            }
            if (!popupOpen)
            {
                if (pressed.HasFlag(XInputButtons.LeftShoulder))
                {
                    player.JumpGamepadOscSection(-1);
                    return;
                }
                if (pressed.HasFlag(XInputButtons.RightShoulder))
                {
                    player.JumpGamepadOscSection(+1);
                    return;
                }
            }
            EnsureFocusInsidePopup(xamlRoot);
            if (dirTriggered)
                NavigateFocus(xamlRoot, dir, popupOpen ? null : _window.ActiveContentFrame);
            if (pressed.HasFlag(XInputButtons.A))
                ActivateFocusedElement(xamlRoot);
            if (pressed.HasFlag(XInputButtons.X))
                player.HandleGamepadAction(GamepadPlayerAction.ToggleDanmaku);
            if (pressed.HasFlag(XInputButtons.Y))
                player.HandleGamepadAction(GamepadPlayerAction.ToggleFullscreen);
            if (ltPressed)
                player.HandleGamepadAction(GamepadPlayerAction.SeekBackwardLarge);
            if (rtPressed)
                player.HandleGamepadAction(GamepadPlayerAction.SeekForwardLarge);
            if (Math.Abs(rightY) > RightDeadzone && nowMs >= _nextVolRepeatAtMs)
            {
                _nextVolRepeatAtMs = nowMs + 130.0;
                player.HandleGamepadAction(rightY > 0 ? GamepadPlayerAction.VolumeUp : GamepadPlayerAction.VolumeDown);
            }
            return;
        }

        if (pressed.HasFlag(XInputButtons.A))
            player.HandleGamepadAction(GamepadPlayerAction.PlayPause);
        if (pressed.HasFlag(XInputButtons.B))
        {
            player.HandleGamepadAction(GamepadPlayerAction.BackOrExitFullscreen);
            return; // page may have navigated away; stop handling this frame
        }
        if (pressed.HasFlag(XInputButtons.X))
            player.HandleGamepadAction(GamepadPlayerAction.ToggleDanmaku);
        if (pressed.HasFlag(XInputButtons.Y))
            player.HandleGamepadAction(GamepadPlayerAction.ToggleFullscreen);
        if (pressed.HasFlag(XInputButtons.LeftShoulder))
            player.HandleGamepadAction(GamepadPlayerAction.PrevOrSpeedDown);
        if (pressed.HasFlag(XInputButtons.RightShoulder))
            player.HandleGamepadAction(GamepadPlayerAction.NextOrSpeedUp);

        if (ltPressed)
            player.HandleGamepadAction(GamepadPlayerAction.SeekBackwardLarge);
        if (rtPressed)
            player.HandleGamepadAction(GamepadPlayerAction.SeekForwardLarge);

        if (dirTriggered)
        {
            switch (dir)
            {
                case Direction.Left:
                    player.HandleGamepadAction(GamepadPlayerAction.SeekBackwardSmall);
                    break;
                case Direction.Right:
                    player.HandleGamepadAction(GamepadPlayerAction.SeekForwardSmall);
                    break;
                case Direction.Up:
                    player.HandleGamepadAction(GamepadPlayerAction.VolumeUp);
                    break;
                case Direction.Down:
                    player.HandleGamepadAction(GamepadPlayerAction.VolumeDown);
                    break;
            }
        }

        // Right stick vertical also adjusts volume smoothly
        if (Math.Abs(rightY) > RightDeadzone && nowMs >= _nextVolRepeatAtMs)
        {
            _nextVolRepeatAtMs = nowMs + 130.0;
            player.HandleGamepadAction(rightY > 0 ? GamepadPlayerAction.VolumeUp : GamepadPlayerAction.VolumeDown);
        }
    }

    private void DispatchBrowseInput(XInputButtons pressed, bool ltPressed, bool rtPressed, Direction dir, bool dirTriggered, short rightY)
    {
        var xamlRoot = _window.Content?.XamlRoot;
        if (xamlRoot is null) return;

        // 1. Open popup / dropdown / flyout always owns input first
        var activePopup = FindActivePopup(xamlRoot);
        if (activePopup is not null)
        {
            if (pressed.HasFlag(XInputButtons.B))
            {
                if (!CloseFocusedComboDropDown(xamlRoot))
                    CloseActivePopup(xamlRoot);
                return;
            }
            EnsureFocusInsidePopup(xamlRoot);
            if (dirTriggered)
                NavigateFocus(xamlRoot, dir, activePopup.Child);
            if (pressed.HasFlag(XInputButtons.A))
                ActivateFocusedElement(xamlRoot);
            return;
        }

        // 2. Menu (Start) toggles left sidebar focus mode
        if (pressed.HasFlag(XInputButtons.Start))
        {
            if (_window.IsSidebarFocusMode)
                _window.ExitSidebarFocusMode(restorePreviousFocus: true);
            else
                _window.EnterSidebarFocusMode();
            return;
        }

        // 3. Dedicated Sidebar Focus Mode: Up/Down moves within nav items, A selects, Menu/B/Right returns to previous card
        if (_window.IsSidebarFocusMode)
        {
            if (pressed.HasFlag(XInputButtons.B) || (dirTriggered && dir == Direction.Right))
            {
                _window.ExitSidebarFocusMode(restorePreviousFocus: true);
                return;
            }
            if (dirTriggered && (dir == Direction.Up || dir == Direction.Down))
            {
                StepSidebarFocus(xamlRoot, dir == Direction.Down ? +1 : -1);
                return;
            }
            if (pressed.HasFlag(XInputButtons.A))
            {
                var focusedNav = FindAncestor<NavigationViewItem>(FocusManager.GetFocusedElement(xamlRoot) as DependencyObject);
                if (focusedNav is not null)
                    _window.ActivateSidebarNavItem(focusedNav);
                else
                    _window.ExitSidebarFocusMode(restorePreviousFocus: true);
                return;
            }
            return;
        }

        // 4. Content Browsing Mode (strictly isolated inside ActiveContentFrame so D-pad never leaks into sidebar)
        if (pressed.HasFlag(XInputButtons.B))
        {
            var focusedObj = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
            if (focusedObj is not null && !IsDescendantOf(focusedObj, _window.ActiveContentFrame))
            {
                _window.FocusActivePageContent();
                return;
            }
            if (_window.ActiveContentElement is IGamepadSearchPage searchBack && searchBack.TryHandleGamepadBack())
                return;
            _window.GoBack();
            return;
        }
        if (pressed.HasFlag(XInputButtons.X))
        {
            _window.ToggleMaximize();
            return;
        }
        if (rtPressed)
        {
            if (TryOpenFocusedCardUpSpace(xamlRoot))
                return;
        }
        if (ltPressed)
        {
            if (_window.ActiveContentElement is IGamepadSearchPage searchBk && searchBk.TryHandleGamepadBackspace())
                return;
        }
        if (pressed.HasFlag(XInputButtons.Back))
        {
            _window.RefreshActivePage();
            return;
        }
        if (pressed.HasFlag(XInputButtons.LeftShoulder))
        {
            _window.StepNavTab(-1);
            return;
        }
        if (pressed.HasFlag(XInputButtons.RightShoulder))
        {
            _window.StepNavTab(+1);
            return;
        }
        if (pressed.HasFlag(XInputButtons.Y))
        {
            _window.OpenSearchPage(fromGamepad: true);
            return;
        }

        if (dirTriggered)
        {
            var focusedObj = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
            if (focusedObj is not null && !IsDescendantOf(focusedObj, _window.ActiveContentFrame))
            {
                // Leaving SearchBox via D-pad Down returns straight into page content
                if (dir == Direction.Down)
                    _window.FocusActivePageContent();
            }
            else
            {
                NavigateFocus(xamlRoot, dir, _window.ActiveContentFrame);
            }
        }

        if (pressed.HasFlag(XInputButtons.A))
        {
            ActivateFocusedElement(xamlRoot);
        }

        if (Math.Abs(rightY) > RightDeadzone)
        {
            float norm = (Math.Abs(rightY) - RightDeadzone) / (float)(32767 - RightDeadzone);
            double deltaY = -Math.Sign(rightY) * norm * norm * 28.0;
            ScrollActivePage(deltaY);
        }
    }

    private void StepSidebarFocus(XamlRoot xamlRoot, int delta)
    {
        var items = _window.GetSidebarNavItems();
        if (items.Count == 0) return;

        var focused = FindAncestor<NavigationViewItem>(FocusManager.GetFocusedElement(xamlRoot) as DependencyObject);
        int idx = focused is not null ? items.IndexOf(focused) : -1;
        if (idx < 0) idx = 0;
        else idx = (idx + delta + items.Count) % items.Count;
        items[idx].Focus(FocusState.Keyboard);
    }

    private bool TryOpenFocusedCardUpSpace(XamlRoot xamlRoot)
    {
        var focused = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
        if (focused is null) return false;

        VideoCardDisplay? card = null;
        DynamicUpDisplay? dynamicUp = null;
        var cur = focused;
        int guard = 0;
        while (cur is not null && guard++ < 16)
        {
            if (cur is ContentControl cc)
            {
                if (cc.Content is VideoCardDisplay c1) { card = c1; break; }
                if (cc.Content is DynamicUpDisplay u1) { dynamicUp = u1; break; }
            }
            if (cur is FrameworkElement fe)
            {
                if (fe.DataContext is VideoCardDisplay c2) { card = c2; break; }
                if (fe.DataContext is DynamicUpDisplay u2) { dynamicUp = u2; break; }
            }
            cur = VisualTreeHelper.GetParent(cur);
        }

        if (card is not null && card.AuthorMid > 0)
        {
            _window.RecordCardFocusBeforeNavigation(card);
            _window.NavigateToUpSpace(new UpSpaceNavigationArgs(card.AuthorMid, card.AuthorName));
            return true;
        }
        if (dynamicUp is not null && !dynamicUp.IsAll && dynamicUp.Mid > 0)
        {
            _window.NavigateToUpSpace(new UpSpaceNavigationArgs(dynamicUp.Mid, dynamicUp.Uname));
            return true;
        }
        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        var cur = node;
        int guard = 0;
        while (cur is not null && guard++ < 64)
        {
            if (cur is T match) return match;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    // -------------------------------------------------------------------------
    // Focus navigation helpers (safe for popups / flyouts / ComboBox dropdowns)
    // -------------------------------------------------------------------------

    private static Popup? FindActivePopup(XamlRoot xamlRoot)
    {
        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot);
        if (popups.Count == 0) return null;

        var focused = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
        Popup? fallback = null;
        foreach (var p in popups)
        {
            if (p.Child is null || p.Child is ToolTip) continue;
            if (focused is not null && IsDescendantOf(focused, p.Child)) return p;
            if (FocusManager.FindFirstFocusableElement(p.Child) is null) continue;
            fallback = p;
        }
        return fallback;
    }

    internal static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        var cur = node;
        int guard = 0;
        while (cur is not null && guard++ < 256)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private static void EnsureFocusInsidePopup(XamlRoot xamlRoot)
    {
        var popup = FindActivePopup(xamlRoot);
        if (popup?.Child is null) return;
        var focused = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
        if (focused is not null && IsDescendantOf(focused, popup.Child)) return;
        if (FocusManager.FindFirstFocusableElement(popup.Child) is UIElement first)
            first.Focus(FocusState.Keyboard);
    }

    private static void NavigateFocus(XamlRoot xamlRoot, Direction dir, DependencyObject? preferredScope = null)
    {
        var navDir = dir switch
        {
            Direction.Up => FocusNavigationDirection.Up,
            Direction.Down => FocusNavigationDirection.Down,
            Direction.Left => FocusNavigationDirection.Left,
            Direction.Right => FocusNavigationDirection.Right,
            _ => FocusNavigationDirection.None
        };
        if (navDir == FocusNavigationDirection.None) return;

        var focused = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;

        // Left/Right on a focused slider adjusts its value (seek bar, volume, style sliders)
        if (focused is Slider slider && slider.Orientation == Orientation.Horizontal &&
            (dir == Direction.Left || dir == Direction.Right))
        {
            double range = slider.Maximum - slider.Minimum;
            double step = range > 100 ? 10 : Math.Max(slider.StepFrequency, range / 20.0);
            double next = slider.Value + (dir == Direction.Right ? step : -step);
            slider.Value = Math.Clamp(next, slider.Minimum, slider.Maximum);
            return;
        }

        var popup = FindActivePopup(xamlRoot);
        DependencyObject? searchRoot = popup?.Child ?? preferredScope ?? xamlRoot.Content;
        if (searchRoot is null) return;

        // TryMoveFocus throws E_INVALIDARG when the focused element is outside SearchRoot,
        // so re-seed focus inside the scope first.
        if (focused is null || !IsDescendantOf(focused, searchRoot))
        {
            if (FocusManager.FindFirstFocusableElement(searchRoot) is UIElement first)
                first.Focus(FocusState.Keyboard);
            return;
        }

        try
        {
            FocusManager.TryMoveFocus(navDir, new FindNextElementOptions { SearchRoot = searchRoot });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Gamepad", $"TryMoveFocus({navDir}) failed: {ex.Message}");
        }
    }

    private static bool CloseFocusedComboDropDown(XamlRoot xamlRoot)
    {
        if (FocusManager.GetFocusedElement(xamlRoot) is ComboBoxItem cbi &&
            ItemsControl.ItemsControlFromItemContainer(cbi) is ComboBox owner)
        {
            owner.IsDropDownOpen = false;
            owner.Focus(FocusState.Keyboard);
            return true;
        }
        return false;
    }

    private static void CloseActivePopup(XamlRoot xamlRoot)
    {
        var popup = FindActivePopup(xamlRoot);
        if (popup is not null)
            popup.IsOpen = false;
    }

    private static void ActivateFocusedElement(XamlRoot xamlRoot)
    {
        if (FocusManager.GetFocusedElement(xamlRoot) is not UIElement el) return;

        switch (el)
        {
            case ToggleSwitch ts:
                ts.IsOn = !ts.IsOn;
                return;
            case ComboBox cb:
                cb.IsDropDownOpen = !cb.IsDropDownOpen;
                return;
            case ComboBoxItem cbi when ItemsControl.ItemsControlFromItemContainer(cbi) is ComboBox owner:
            {
                int idx = owner.IndexFromContainer(cbi);
                if (idx >= 0) owner.SelectedIndex = idx;
                owner.IsDropDownOpen = false;
                owner.Focus(FocusState.Keyboard);
                return;
            }
            case Slider:
                return;
            case ListViewItem lvi when TryInvokeListItem(lvi):
                return;
            case GridViewItem gvi when TryInvokeListItem(gvi):
                return;
        }

        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(el);
        if (peer is null) return;

        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoker)
        {
            invoker.Invoke();
        }
        else if (peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider selector)
        {
            selector.Select();
        }
        else if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggler)
        {
            toggler.Toggle();
        }
        else if (peer.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expander)
        {
            if (expander.ExpandCollapseState == Microsoft.UI.Xaml.Automation.ExpandCollapseState.Collapsed)
                expander.Expand();
            else
                expander.Collapse();
        }
    }

    private static bool TryInvokeListItem(SelectorItem item)
    {
        if (ItemsControl.ItemsControlFromItemContainer(item) is ListViewBase owner)
        {
            bool handled = false;
            if (owner.SelectionMode is ListViewSelectionMode.Single or ListViewSelectionMode.Multiple or ListViewSelectionMode.Extended)
            {
                int idx = owner.IndexFromContainer(item);
                if (idx >= 0)
                {
                    if (owner.SelectionMode == ListViewSelectionMode.Single)
                    {
                        // In WinUI 3, ListViewItemAutomationPeer does not expose ISelectionItemProvider
                        // on the container peer itself, so set SelectedIndex directly.
                        if (owner.SelectedIndex != idx)
                            owner.SelectedIndex = idx;
                    }
                    else
                    {
                        item.IsSelected = !item.IsSelected;
                    }
                    handled = true;
                }
            }

            if (owner.IsItemClickEnabled)
            {
                var clickPeer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
                if (clickPeer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoker)
                {
                    invoker.Invoke();
                    return true;
                }
            }

            if (handled)
                return true;

            // Non-selectable, non-clickable ListViewItem containing a primary action button
            if (FindFirstVisibleEnabledButton(item) is ButtonBase childBtn)
            {
                var btnPeer = FrameworkElementAutomationPeer.CreatePeerForElement(childBtn);
                if (btnPeer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider btnInvoker)
                {
                    btnInvoker.Invoke();
                    return true;
                }
            }
        }

        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
        if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider fallbackInvoker)
        {
            fallbackInvoker.Invoke();
            return true;
        }
        if (peer?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider sel)
        {
            sel.Select();
            return true;
        }
        return false;
    }

    private static ButtonBase? FindFirstVisibleEnabledButton(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        int guard = 0;
        while (queue.Count > 0 && guard++ < 256)
        {
            var cur = queue.Dequeue();
            if (!ReferenceEquals(cur, root) && cur is ButtonBase btn &&
                btn.Visibility == Visibility.Visible && btn.IsEnabled)
            {
                return btn;
            }
            if (cur is UIElement ue && ue.Visibility != Visibility.Visible)
                continue;
            int count = VisualTreeHelper.GetChildrenCount(cur);
            for (int i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(cur, i));
        }
        return null;
    }

    private void ScrollActivePage(double deltaY)
    {
        if (_window.ActiveContentElement is not DependencyObject root) return;
        var sv = FindLargestScrollViewer(root);
        if (sv is null || sv.ScrollableHeight <= 1) return;
        double next = Math.Clamp(sv.VerticalOffset + deltaY, 0, sv.ScrollableHeight);
        sv.ChangeView(null, next, null, disableAnimation: true);
    }

    private static ScrollViewer? FindLargestScrollViewer(DependencyObject root)
    {
        ScrollViewer? best = null;
        double bestArea = 0;
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (cur is ScrollViewer sv && sv.Visibility == Visibility.Visible && sv.ScrollableHeight > 10)
            {
                double area = sv.ActualWidth * sv.ActualHeight;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = sv;
                }
            }
            int count = VisualTreeHelper.GetChildrenCount(cur);
            for (int i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(cur, i));
        }
        return best;
    }

    private static Direction ReadDirection(XInputButtons buttons, short lx, short ly)
    {
        if (buttons.HasFlag(XInputButtons.DPadLeft) || lx < -LeftDeadzone) return Direction.Left;
        if (buttons.HasFlag(XInputButtons.DPadRight) || lx > LeftDeadzone) return Direction.Right;
        if (buttons.HasFlag(XInputButtons.DPadUp) || ly > LeftDeadzone) return Direction.Up;
        if (buttons.HasFlag(XInputButtons.DPadDown) || ly < -LeftDeadzone) return Direction.Down;
        return Direction.None;
    }

    private void ResetStateKeepButtons()
    {
        // After a failure keep the current button snapshot so a held button does not re-fire every frame
        if (XInputInterop.TryGetFirstConnectedState(out var st, out _))
            _prevButtons = (XInputButtons)st.Gamepad.Buttons;
        _prevDir = Direction.None;
        _nextDirRepeatAtMs = 0;
    }

    private void ResetState()
    {
        _prevButtons = XInputButtons.None;
        _prevLt = false;
        _prevRt = false;
        _prevDir = Direction.None;
        _nextDirRepeatAtMs = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
    }
}
