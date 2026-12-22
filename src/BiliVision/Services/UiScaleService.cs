using System.ComponentModel;
using BiliVision.Core.Settings;
using Microsoft.UI.Xaml;

namespace BiliVision.Services;

/// <summary>
/// Centralized live UI scaling service for 4K TV / couch viewing.
/// Scales typography, card metrics, sidebar chrome, and comments readability via crisp native DirectWrite
/// tokens while keeping libmpv's 4K D3D11 SwapChain completely unscaled and pixel-sharp.
/// </summary>
public sealed class UiScaleService : INotifyPropertyChanged
{
    public static UiScaleService Current { get; } = new();

    private int _scalePercent = 100;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<int>? ScaleChanged;

    private UiScaleService()
    {
        _scalePercent = AppSettings.NormalizeUiScalePercent(AppServices.Settings.Current.UiScalePercent);
    }

    public int ScalePercent => _scalePercent;
    public double Factor => _scalePercent / 100.0;

    // Extra readability boost specifically for comments on 4K TV couch distances
    private double CommentFactor => Factor <= 1.0 ? 1.0 : 1.0 + (Factor - 1.0) * 1.18;

    public void SetScalePercent(int percent, bool save = true)
    {
        int normalized = AppSettings.NormalizeUiScalePercent(percent);
        if (normalized == _scalePercent) return;
        _scalePercent = normalized;
        if (save)
        {
            AppServices.Settings.Current.UiScalePercent = normalized;
            AppServices.Settings.Save();
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        ScaleChanged?.Invoke(normalized);
        AppLog.Info("UiScale", $"UI scale updated to {normalized}%");
    }

    // Video Card tokens
    public double CardTitleFontSize => Math.Round(13.0 * Factor, 1);
    public double CardTitleHeight => Math.Round(38.0 * Factor);
    public double CardAuthorFontSize => Math.Round(12.0 * Factor, 1);
    public double CardMetaFontSize => Math.Round(11.0 * Factor, 1);
    public double CardBadgeFontSize => Math.Round(10.5 * Factor, 1);
    public double CardExtraHeight => Math.Round(114.0 * Factor);

    // Comments Panel tokens (extra readability boost on 4K TV)
    public double CommentBodyFontSize => Math.Round(13.5 * CommentFactor, 1);
    public double CommentBodyLineHeight => Math.Round(20.0 * CommentFactor);
    public double CommentAuthorFontSize => Math.Round(12.5 * CommentFactor, 1);
    public double CommentMetaFontSize => Math.Round(11.5 * CommentFactor, 1);
    public double CommentBadgeFontSize => Math.Round(10.0 * CommentFactor, 1);
    public double CommentSubFontSize => Math.Round(12.5 * CommentFactor, 1);
    public double CommentSubLineHeight => Math.Round(18.0 * CommentFactor);
    public double CommentSubMetaFontSize => Math.Round(11.0 * CommentFactor, 1);
    public double CommentAvatarSize => Math.Round(28.0 * Factor);
    public GridLength CommentAvatarColWidth => new(Math.Round(32.0 * Factor));

    // Player SidePanel & OSC tokens
    public double SidePanelWidthNormal => Math.Round(360.0 * Math.Min(Factor, 1.55));
    public double SidePanelWidthDrawer => Math.Round(400.0 * Math.Min(Factor, 1.55));
    public double SideTabFontSize => Math.Round(13.5 * Factor, 1);
    public double DetailTitleFontSize => Math.Round(15.5 * Factor, 1);
    public double DetailOwnerFontSize => Math.Round(13.5 * Factor, 1);
    public double DetailBodyFontSize => Math.Round(12.5 * Factor, 1);
    public double DetailAvatarSize => Math.Round(32.0 * Factor);
    public double OscTitleFontSize => Math.Round(14.5 * Math.Min(Factor, 1.45), 1);
    public double OscButtonFontSize => Math.Round(12.5 * Math.Min(Factor, 1.45), 1);
    public double OscIconFontSize => Math.Round(15.0 * Math.Min(Factor, 1.45), 1);
    public GridLength RelatedThumbWidth => new(Math.Round(116.0 * Math.Min(Factor, 1.45)));
    public double RelatedThumbHeight => Math.Round(66.0 * Math.Min(Factor, 1.45));

    // Shell, Headers & Gamepad Hint HUD tokens
    public double PageTitleFontSize => Math.Round(22.0 * Math.Min(Factor, 1.45), 1);
    public double SectionTitleFontSize => Math.Round(15.5 * Math.Min(Factor, 1.45), 1);
    public double BodyFontSize => Math.Round(13.5 * Math.Min(Factor, 1.45), 1);
    public double SecondaryFontSize => Math.Round(12.0 * Math.Min(Factor, 1.45), 1);
    public double HintFontSize => Math.Round(13.5 * Math.Min(Factor, 1.4), 1);
    public double HintBadgeFontSize => Math.Round(11.5 * Math.Min(Factor, 1.4), 1);
    public double NavCompactPaneLength => Math.Round(56.0 * Math.Min(Factor, 1.3));
    public double NavOpenPaneLength => Math.Round(192.0 * Math.Min(Factor, 1.4));
    public double TitleBarHeightPx => Math.Round(48.0 * Math.Min(Factor, 1.25));
    public double UpAvatarSize => Math.Round(72.0 * Math.Min(Factor, 1.35));
}
