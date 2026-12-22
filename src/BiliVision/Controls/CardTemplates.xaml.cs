using BiliVision.Models;
using Microsoft.UI.Xaml;

namespace BiliVision.Controls;

public sealed partial class CardTemplates : ResourceDictionary
{
    public CardTemplates()
    {
        InitializeComponent();
    }

    private void AuthorBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is VideoCardDisplay card && card.AuthorMid > 0)
        {
            App.MainWin?.RecordCardFocusBeforeNavigation(card);
            App.MainWin?.NavigateToUpSpace(new UpSpaceNavigationArgs(card.AuthorMid, card.AuthorName));
        }
    }

    private void ContextPlay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is VideoCardDisplay card)
        {
            App.MainWin?.RecordCardFocusBeforeNavigation(card);
            App.MainWin?.NavigateToPlayer(new PlayerNavigationArgs
            {
                Bvid = card.Source.Bvid,
                Aid = card.Source.Aid,
                Cid = card.Source.Cid,
                Title = card.Source.Title,
                IsBangumi = card.Source.IsBangumi,
                EpId = card.Source.EpId
            });
        }
    }

    private void ContextUpSpace_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is VideoCardDisplay card && card.AuthorMid > 0)
        {
            App.MainWin?.RecordCardFocusBeforeNavigation(card);
            App.MainWin?.NavigateToUpSpace(new UpSpaceNavigationArgs(card.AuthorMid, card.AuthorName));
        }
    }
}
