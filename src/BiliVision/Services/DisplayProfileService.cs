using BiliVision.Core.Settings;
using BiliVision.Interop;

namespace BiliVision.Services;

public sealed record DisplayProfileSwitchArgs(
    DisplayIdentity Display,
    DisplayProfile Profile,
    bool IsInitial,
    bool IsNewProfile,
    bool UiScaleChanged,
    bool DanmakuFontChanged,
    bool SubtitleFontChanged,
    bool HdrModeChanged);

/// <summary>
/// Tracks which physical display (TV / monitor) the app window is currently on using hardware EDID
/// + friendly name and automatically loads/saves that screen's dedicated visual profile
/// (UI scale, danmaku font size, subtitle font size, HDR output mode).
/// </summary>
public sealed class DisplayProfileService
{
    public static DisplayProfileService Current { get; } = new();

    public DisplayIdentity? CurrentDisplay { get; private set; }

    public string CurrentDisplayShortName
    {
        get
        {
            var d = CurrentDisplay;
            if (d is null) return "默认屏幕";
            if (!string.IsNullOrWhiteSpace(d.FriendlyName)) return d.FriendlyName;
            if (!string.IsNullOrWhiteSpace(d.DeviceName)) return d.DeviceName;
            return "默认屏幕";
        }
    }

    public string CurrentDisplayLabel
    {
        get
        {
            var d = CurrentDisplay;
            if (d is null) return "默认屏幕";
            string name = CurrentDisplayShortName;
            if (d.PhysicalWidth > 0 && d.PhysicalHeight > 0)
                return $"{name} ({d.PhysicalWidth}×{d.PhysicalHeight})";
            return name;
        }
    }

    public event Action<DisplayProfileSwitchArgs>? DisplayProfileSwitched;

    private DisplayProfileService()
    {
    }

    /// <summary>
    /// Queries which display currently hosts <paramref name="hwnd"/>. If the display changed (or on initial bind),
    /// activates that display's saved profile, updates live UI scale, and notifies subscribers.
    /// </summary>
    public bool RefreshForWindow(nint hwnd, bool force = false)
    {
        if (hwnd == 0) return false;

        DisplayIdentity? identity;
        try
        {
            identity = DisplayInfo.QueryIdentity(hwnd);
        }
        catch (Exception ex)
        {
            AppLog.Warn("DisplayProfile", $"QueryIdentity failed: {ex.Message}");
            return false;
        }

        if (identity is null) return false;

        bool isInitial = CurrentDisplay is null;
        if (!force && !isInitial &&
            string.Equals(CurrentDisplay!.DisplayKey, identity.DisplayKey, StringComparison.Ordinal))
        {
            // Keep resolution / label fresh even if monitor identity didn't change (e.g. resolution change)
            if (CurrentDisplay != identity)
                CurrentDisplay = identity;
            return false;
        }

        var settings = AppServices.Settings.Current;
        int prevScale = settings.UiScalePercent;
        int prevDm = settings.DanmakuFontSize;
        int prevSub = settings.SubtitleFontSize;
        HdrOutputMode prevHdr = settings.HdrOutputMode;
        int prevPeak = settings.HdrTargetPeakOverride;

        var profile = AppServices.Settings.ActivateDisplayProfile(
            identity.DisplayKey,
            string.IsNullOrWhiteSpace(identity.FriendlyName) ? identity.DeviceName : identity.FriendlyName,
            out bool isNewProfile);

        CurrentDisplay = identity;

        UiScaleService.Current.SetScalePercent(profile.UiScalePercent, save: false);

        bool scaleChanged = !isInitial && prevScale != profile.UiScalePercent;
        bool dmChanged = !isInitial && prevDm != profile.DanmakuFontSize;
        bool subChanged = !isInitial && prevSub != profile.SubtitleFontSize;
        bool hdrChanged = !isInitial && (prevHdr != profile.HdrOutputMode || prevPeak != profile.HdrTargetPeakOverride);

        AppLog.Info(
            "DisplayProfile",
            $"{(isInitial ? "Bound" : "Switched")} display key='{identity.DisplayKey}' name='{CurrentDisplayLabel}' new={isNewProfile} " +
            $"scale={profile.UiScalePercent}% dmFont={profile.DanmakuFontSize}px subFont={profile.SubtitleFontSize} hdr={profile.HdrOutputMode} peak={profile.HdrTargetPeakOverride}");

        DisplayProfileSwitched?.Invoke(new DisplayProfileSwitchArgs(
            identity,
            profile,
            isInitial,
            isNewProfile,
            scaleChanged,
            dmChanged,
            subChanged,
            hdrChanged));

        return true;
    }
}
