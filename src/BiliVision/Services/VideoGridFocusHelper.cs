using BiliVision.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliVision.Services;

public interface IVideoCardHostPage
{
    void RecordFocusedCard(VideoCardDisplay card);
}

/// <summary>
/// Reliably restores ScrollViewer offset and keyboard/gamepad focus to the exact video card
/// the user opened before navigating to PlayerPage or UpSpacePage (handling GridView virtualization).
/// </summary>
public static class VideoGridFocusHelper
{
    public static void RestoreFocus(
        Page page,
        GridView grid,
        ScrollViewer? scrollViewer,
        IList<VideoCardDisplay> items,
        double savedScrollOffset,
        string? targetBvid)
    {
        if (items.Count == 0) return;

        VideoCardDisplay? targetItem = null;
        if (!string.IsNullOrWhiteSpace(targetBvid))
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].Source.Bvid, targetBvid, StringComparison.Ordinal))
                {
                    targetItem = items[i];
                    break;
                }
            }
        }

        page.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            try
            {
                var sv = scrollViewer ?? Views.HomePage.FindScrollViewer(grid);
                if (savedScrollOffset > 0 && sv is not null)
                {
                    sv.ChangeView(null, savedScrollOffset, null, disableAnimation: true);
                }

                if (targetItem is null) return;

                // Ensure the virtualized container is realized, then place Keyboard focus on it
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    if (!grid.IsLoaded)
                    {
                        await Task.Delay(30);
                        continue;
                    }

                    if (grid.ContainerFromItem(targetItem) is Control container)
                    {
                        container.Focus(FocusState.Keyboard);
                        return;
                    }

                    grid.ScrollIntoView(targetItem, ScrollIntoViewAlignment.Default);
                    grid.UpdateLayout();
                    if (grid.ContainerFromItem(targetItem) is Control realized)
                    {
                        realized.Focus(FocusState.Keyboard);
                        return;
                    }

                    await Task.Delay(35);
                }
            }
            catch
            {
                // Ignore if page navigated away mid-restore
            }
        });
    }
}
