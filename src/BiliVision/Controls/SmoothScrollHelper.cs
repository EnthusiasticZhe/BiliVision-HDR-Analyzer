using System.Diagnostics;
using System.Runtime.CompilerServices;
using BiliVision.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace BiliVision.Controls;

/// <summary>
/// Intercepts discrete mouse-wheel scrolling on a ScrollViewer and drives it
/// on CompositionTarget.Rendering at the display's native refresh rate (60/120/144+ Hz).
/// Touchpads, touch, scrollbar dragging, keyboard, and gamepad scrolling stay native.
/// </summary>
public static class SmoothScrollHelper
{
    private static readonly ConditionalWeakTable<ScrollViewer, SmoothScrollSession> Sessions = new();

    public static void Attach(ListViewBase listView)
    {
        if (TryAttachDescendantScrollViewer(listView))
            return;

        RoutedEventHandler? onLoaded = null;
        onLoaded = (_, _) =>
        {
            if (TryAttachDescendantScrollViewer(listView) && onLoaded is not null)
            {
                listView.Loaded -= onLoaded;
                onLoaded = null;
            }
        };
        listView.Loaded += onLoaded;
    }

    public static void Attach(ScrollViewer scrollViewer)
    {
        if (Sessions.TryGetValue(scrollViewer, out _))
            return;

        var session = new SmoothScrollSession(scrollViewer);
        Sessions.Add(scrollViewer, session);
    }

    private static bool TryAttachDescendantScrollViewer(DependencyObject root)
    {
        var sv = FindDescendant<ScrollViewer>(root);
        if (sv is null) return false;
        Attach(sv);
        return true;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private sealed class SmoothScrollSession
    {
        private readonly ScrollViewer _scrollViewer;
        private readonly SmoothScrollPhysics _physics = new();
        private UIElement? _wheelTarget;
        private bool _rendering;
        private bool _hasApplied;
        private double _lastAppliedOffset;
        private long _lastTick;

        public SmoothScrollSession(ScrollViewer scrollViewer)
        {
            _scrollViewer = scrollViewer;
            _scrollViewer.Loaded += (_, _) => EnsureWheelTarget();
            _scrollViewer.Unloaded += (_, _) => StopRendering();
            EnsureWheelTarget();
        }

        private void EnsureWheelTarget()
        {
            if (_wheelTarget is not null) return;

            UIElement? candidate = VisualTreeHelper.GetChildrenCount(_scrollViewer) > 0
                ? VisualTreeHelper.GetChild(_scrollViewer, 0) as UIElement
                : _scrollViewer.Content as UIElement;

            if (candidate is null) return;

            _wheelTarget = candidate;
            _wheelTarget.PointerWheelChanged += OnPointerWheelChanged;
        }

        private static bool IsModifierDown(VirtualKey key)
            => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

        private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (e.Handled) return;
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
            if (IsModifierDown(VirtualKey.Control) || IsModifierDown(VirtualKey.Shift)) return;

            var props = e.GetCurrentPoint(_scrollViewer).Properties;
            if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0) return;

            double scrollable = _scrollViewer.ScrollableHeight;
            if (scrollable <= 0.5) return;

            double actual = _scrollViewer.VerticalOffset;
            if (_physics.IsAnimating && _hasApplied && Math.Abs(actual - _lastAppliedOffset) > 4.0)
                _physics.SyncFromExternal(actual);

            double nowSec = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            if (_physics.AddWheelDelta(props.MouseWheelDelta, actual, _scrollViewer.ViewportHeight, scrollable, nowSec))
            {
                e.Handled = true;
                StartRendering();
            }
        }

        private void StartRendering()
        {
            if (_rendering) return;
            _rendering = true;
            _hasApplied = false;
            _lastTick = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnRendering;
        }

        private void StopRendering()
        {
            if (!_rendering) return;
            _rendering = false;
            _hasApplied = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, object e)
        {
            if (!_scrollViewer.IsLoaded)
            {
                StopRendering();
                return;
            }

            double actual = _scrollViewer.VerticalOffset;
            if (_hasApplied && Math.Abs(actual - _lastAppliedOffset) > 4.0)
            {
                _physics.SyncFromExternal(actual);
                StopRendering();
                return;
            }

            long nowTick = Stopwatch.GetTimestamp();
            double dt = (double)(nowTick - _lastTick) / Stopwatch.Frequency;
            _lastTick = nowTick;

            bool keepGoing = _physics.Step(dt, _scrollViewer.ScrollableHeight);
            _scrollViewer.ChangeView(null, _physics.CurrentOffset, null, disableAnimation: true);
            _lastAppliedOffset = _physics.CurrentOffset;
            _hasApplied = true;

            if (!keepGoing)
                StopRendering();
        }
    }
}
