using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using WinRT;

namespace BiliVision.Controls;

/// <summary>
/// Lays out its children with a fixed width:height ratio (default 16:9) so video covers
/// scale together with the card width instead of staying a fixed 264x156.
/// </summary>
public sealed partial class AspectRatioPanel : Panel
{
    public double Ratio { get; set; } = 9.0 / 16.0;

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? 300
            : Math.Min(availableSize.Width, 640);
        double h = Math.Round(w * Ratio);
        var size = new Size(w, h);
        foreach (var child in Children)
            child.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double w = finalSize.Width;
        double h = Math.Round(w * Ratio);
        var rect = new Rect(0, 0, w, h);
        foreach (var child in Children)
            child.Arrange(rect);
        return new Size(w, h);
    }
}

/// <summary>
/// Makes a GridView + ItemsWrapGrid fill the whole row: picks a column count from the
/// available width (larger cards on 2K/4K) and stretches each slot so no gap remains on the right.
/// </summary>
public static class AdaptiveCardGrid
{
    private const double ItemGap = 14;

    public static void Attach(GridView grid, double extraHeight = 114)
    {
        SmoothScrollHelper.Attach(grid);
        grid.SizeChanged += (_, _) => Update(grid, extraHeight);
        grid.Loaded += (_, _) => Update(grid, extraHeight);

        // ItemsPanelRoot is often null on Loaded when items load asynchronously;
        // ContainerContentChanging fires once the first item realizes ItemsWrapGrid, then unsubscribes.
        Windows.Foundation.TypedEventHandler<ListViewBase, ContainerContentChangingEventArgs>? onContainerChanging = null;
        onContainerChanging = (_, _) =>
        {
            if (Update(grid, extraHeight) && onContainerChanging is not null)
            {
                grid.ContainerContentChanging -= onContainerChanging;
                onContainerChanging = null;
            }
        };
        grid.ContainerContentChanging += onContainerChanging;

        var weakGrid = new WeakReference<GridView>(grid);
        Action<int>? onScaleChanged = null;
        onScaleChanged = _ =>
        {
            if (!weakGrid.TryGetTarget(out var target))
            {
                if (onScaleChanged is not null)
                    UiScaleService.Current.ScaleChanged -= onScaleChanged;
                return;
            }
            Update(target, extraHeight, force: true);
        };
        UiScaleService.Current.ScaleChanged += onScaleChanged;
    }

    private static ItemsWrapGrid? GetWrapGrid(GridView grid)
    {
        var panel = grid.ItemsPanelRoot;
        if (panel is null) return null;
        if (panel is ItemsWrapGrid direct) return direct;
        try { return panel.As<ItemsWrapGrid>(); }
        catch { return null; }
    }

    private static bool Update(GridView grid, double extraHeight, bool force = false)
    {
        try
        {
            var wrap = GetWrapGrid(grid);
            if (wrap is null) return false;
            double available = grid.ActualWidth - grid.Padding.Left - grid.Padding.Right - 2;
            if (available < 100) return false;

            double scale = UiScaleService.Current.Factor;
            // Wider windows get bigger cards; UI scale grows cards so 4K TVs show fewer, larger, sharper cards
            double baseMinCard = available switch
            {
                >= 3000 => 400,
                >= 2200 => 350,
                >= 1600 => 310,
                _ => 260
            };
            double minCard = Math.Round(baseMinCard * scale);
            double scaledExtraHeight = Math.Round(extraHeight * scale);

            // GridView has Margin right = -ItemGap in XAML, so 'available' already includes the
            // trailing gap of the last column -> the last card's edge aligns with the page padding.
            int columns = Math.Max(1, (int)Math.Floor(available / (minCard + ItemGap)));
            double slot = Math.Floor(available / columns);
            double content = Math.Max(160, slot - ItemGap - 8); // container margin + padding (4+4)
            double cover = Math.Round(content * 9.0 / 16.0);
            double targetHeight = cover + scaledExtraHeight;

            if (force ||
                Math.Abs(wrap.ItemWidth - slot) > 0.5 ||
                Math.Abs(wrap.ItemHeight - targetHeight) > 0.5 ||
                double.IsNaN(wrap.ItemWidth))
            {
                wrap.ItemWidth = slot;
                wrap.ItemHeight = targetHeight;
                AppLog.Info("AdaptiveCardGrid", $"Layout {grid.Name}: avail={available:F0} scale={UiScaleService.Current.ScalePercent}% cols={columns} item={slot:F0}x{wrap.ItemHeight:F0}");
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("AdaptiveCardGrid", $"Update failed: {ex.Message}");
            return false;
        }
    }
}
