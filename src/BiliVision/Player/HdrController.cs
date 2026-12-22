using System.Globalization;
using BiliVision.Core.Settings;
using BiliVision.Interop;

namespace BiliVision.Player;

public sealed record HdrStatusSnapshot(
    DisplayInfo? Display,
    HdrOutputMode EffectiveMode,
    bool PassthroughActive,
    float TargetPeakNits,
    float SdrWhiteNits,
    string SwapChainFormat);

/// <summary>
/// Configures libmpv gpu-next + libplacebo HDR/Dolby Vision output & subtitle styling.
/// </summary>
public static class HdrController
{
    public const string SpdifCodecs = "eac3,ac3,truehd,dts-hd";

    public static string GetRequiredSwapChainFormat(HdrOutputMode effective) => effective switch
    {
        HdrOutputMode.Passthrough => "rgb10_a2",
        HdrOutputMode.DolbyVisionTvLed => "rgba16f",
        _ => "rgba8"
    };

    public static bool RequiresEngineRecreate(HdrStatusSnapshot? current, HdrOutputMode nextRequested, nint hwnd)
    {
        DisplayInfo? display = null;
        if (hwnd != 0)
        {
            try { display = DisplayInfo.Query(hwnd); }
            catch (Exception ex) { AppLog.Warn("HdrController", $"DisplayInfo.Query failed: {ex.Message}"); }
        }
        var (nextEffective, _) = ResolveEffectiveMode(nextRequested, display);
        string nextFormat = GetRequiredSwapChainFormat(nextEffective);
        return current is null || !string.Equals(current.SwapChainFormat, nextFormat, StringComparison.Ordinal);
    }

    public static HdrStatusSnapshot ConfigurePreInitOptions(
        nint mpvHandle,
        nint hwnd,
        AppSettings settings,
        HdrOutputMode? modeOverride = null)
    {
        DisplayInfo? display = null;
        if (hwnd != 0)
        {
            try { display = DisplayInfo.Query(hwnd); }
            catch (Exception ex) { AppLog.Warn("HdrController", $"DisplayInfo.Query failed: {ex.Message}"); }
        }

        float edidPeak = display is { IsHdr: true, MaxLuminance: > 0 } ? display.MaxLuminance : 1000f;
        float peak = settings.HdrTargetPeakOverride > 0 ? settings.HdrTargetPeakOverride : edidPeak;
        float sdrWhite = display is { SdrWhiteNits: > 0 } ? display.SdrWhiteNits : 203f;

        SetOpt(mpvHandle, "hdr-compute-peak", "yes");
        SetOpt(mpvHandle, "tone-mapping", settings.ToneMappingCurve);

        HdrOutputMode requested = modeOverride ?? settings.HdrOutputMode;
        var (effective, passthrough) = ResolveEffectiveMode(requested, display);
        string swapFormat = GetRequiredSwapChainFormat(effective);
        switch (effective)
        {
            case HdrOutputMode.KeepDesktopHdr:
                // Keep Windows desktop Dolby Vision / HDR untouched: present an ordinary sRGB composition swapchain
                // (identical to WinUI 3 XAML) without HDR10 PQ/scRGB promotion or SetHDRMetaData takeover.
                SetOpt(mpvHandle, "target-colorspace-hint", "no");
                SetOpt(mpvHandle, "d3d11-output-csp", "srgb");
                SetOpt(mpvHandle, "d3d11-output-format", "rgba8");
                SetOpt(mpvHandle, "target-trc", "srgb");
                SetOpt(mpvHandle, "target-prim", "bt.709");
                SetOpt(mpvHandle, "target-gamut", "auto");
                SetOpt(mpvHandle, "target-peak", "auto");
                SetOpt(mpvHandle, "target-contrast", "auto");
                SetOpt(mpvHandle, "hdr-reference-white", "auto");
                SetOpt(mpvHandle, "sub-hdr-peak", "auto");
                break;

            case HdrOutputMode.DolbyVisionTvLed:
                // Desktop Dolby Vision Full-Brightness scRGB 16F:
                // - d3d11-output-csp=linear + rgba16f creates DXGI_COLOR_SPACE_RGB_FULL_G10_NONE_P709 (scRGB)
                // - target-trc=scrgb scales linear light relative to 80 nits (1.0 = 80 nits, 2147 nits = 26.84)
                // - target-prim=bt.709 matches scRGB basis while target-gamut=bt.2020 preserves wide-gamut negative/extended floats
                // - target-colorspace-hint=no prevents DXGI HDR10 PQ metadata takeover so Desktop Dolby Vision stays active
                SetOpt(mpvHandle, "target-colorspace-hint", "no");
                SetOpt(mpvHandle, "d3d11-output-csp", "linear");
                SetOpt(mpvHandle, "d3d11-output-format", "rgba16f");
                SetOpt(mpvHandle, "target-trc", "scrgb");
                SetOpt(mpvHandle, "target-prim", "bt.709");
                SetOpt(mpvHandle, "target-gamut", "bt.2020");
                SetOpt(mpvHandle, "target-peak", peak.ToString("F0", CultureInfo.InvariantCulture));
                SetOpt(mpvHandle, "target-contrast", "inf");
                SetOpt(mpvHandle, "hdr-reference-white", sdrWhite.ToString("F0", CultureInfo.InvariantCulture));
                SetOpt(mpvHandle, "sub-hdr-peak", sdrWhite.ToString("F0", CultureInfo.InvariantCulture));
                break;

            case HdrOutputMode.Passthrough:
                SetOpt(mpvHandle, "target-colorspace-hint", "yes");
                SetOpt(mpvHandle, "target-colorspace-hint-mode", "target");
                SetOpt(mpvHandle, "d3d11-output-csp", "pq");
                SetOpt(mpvHandle, "d3d11-output-format", "rgb10_a2");
                SetOpt(mpvHandle, "target-trc", "pq");
                SetOpt(mpvHandle, "target-prim", "bt.2020");
                SetOpt(mpvHandle, "target-gamut", "auto");
                SetOpt(mpvHandle, "target-peak", peak.ToString("F0", CultureInfo.InvariantCulture));
                SetOpt(mpvHandle, "target-contrast", "inf");
                SetOpt(mpvHandle, "hdr-reference-white", sdrWhite.ToString("F0", CultureInfo.InvariantCulture));
                SetOpt(mpvHandle, "sub-hdr-peak", sdrWhite.ToString("F0", CultureInfo.InvariantCulture));
                break;

            default: // SdrToneMap
                SetOpt(mpvHandle, "target-colorspace-hint", "no");
                SetOpt(mpvHandle, "d3d11-output-csp", "srgb");
                SetOpt(mpvHandle, "d3d11-output-format", "rgba8");
                SetOpt(mpvHandle, "target-trc", "srgb");
                SetOpt(mpvHandle, "target-prim", "bt.709");
                SetOpt(mpvHandle, "target-gamut", "auto");
                SetOpt(mpvHandle, "target-peak", "auto");
                SetOpt(mpvHandle, "target-contrast", "auto");
                SetOpt(mpvHandle, "hdr-reference-white", "auto");
                SetOpt(mpvHandle, "sub-hdr-peak", "auto");
                break;
        }

        ApplySubtitleStylePreInit(mpvHandle, settings);

        // Enable S/PDIF / HDMI bitstream passthrough only at 1.0x speed (compressed IEC61937
        // frames cannot be time-stretched and cause severe stuttering/crackling at non-1.0x).
        // mpv's ao_wasapi automatically negotiates exclusive IEC61937 only for bitstream tracks
        // while keeping normal PCM tracks (AAC/FLAC) in stable shared mode unless AudioExclusive is on.
        bool spdif = settings.AudioSpdifPassthrough && Math.Abs(settings.PlaybackSpeed - 1.0) < 0.01;
        if (spdif)
            SetOpt(mpvHandle, "audio-spdif", SpdifCodecs);
        if (settings.AudioExclusive)
            SetOpt(mpvHandle, "audio-exclusive", "yes");

        AppLog.Info("HdrController", $"PreInit req={requested} eff={effective} fmt={swapFormat} passthrough={passthrough} peak={peak:F0} sdrWhite={sdrWhite:F0} spdif={spdif} audioExcl={settings.AudioExclusive} speed={settings.PlaybackSpeed:F2}");
        return new HdrStatusSnapshot(display, effective, passthrough, peak, sdrWhite, swapFormat);
    }

    public static HdrStatusSnapshot ApplyRuntime(MpvEngine engine, nint hwnd, AppSettings settings)
    {
        DisplayInfo? display = null;
        if (hwnd != 0)
        {
            try { display = DisplayInfo.Query(hwnd); }
            catch (Exception ex) { AppLog.Warn("HdrController", $"DisplayInfo.Query failed: {ex.Message}"); }
        }

        float edidPeak = display is { IsHdr: true, MaxLuminance: > 0 } ? display.MaxLuminance : 1000f;
        float peak = settings.HdrTargetPeakOverride > 0 ? settings.HdrTargetPeakOverride : edidPeak;
        float sdrWhite = display is { SdrWhiteNits: > 0 } ? display.SdrWhiteNits : 203f;

        engine.TrySetProperty("hwdec", settings.HardwareDecoding);
        engine.TrySetProperty("hdr-compute-peak", "yes");
        engine.TrySetProperty("tone-mapping", settings.ToneMappingCurve);

        ApplySubtitleStyleRuntime(engine, settings);
        bool spdif = settings.AudioSpdifPassthrough && Math.Abs(settings.PlaybackSpeed - 1.0) < 0.01;
        engine.TrySetProperty("audio-spdif", spdif ? SpdifCodecs : "");
        engine.TrySetProperty("audio-exclusive", settings.AudioExclusive ? "yes" : "no");

        var (effective, passthrough) = ResolveEffectiveMode(settings.HdrOutputMode, display);
        string reqFormat = GetRequiredSwapChainFormat(effective);
        if (!string.Equals(engine.InitialHdrStatus.SwapChainFormat, reqFormat, StringComparison.Ordinal))
        {
            AppLog.Warn("HdrController", $"Skip runtime HDR mutation: active swapchain format '{engine.InitialHdrStatus.SwapChainFormat}' != required '{reqFormat}'");
            return engine.InitialHdrStatus;
        }

        switch (effective)
        {
            case HdrOutputMode.KeepDesktopHdr:
                engine.TrySetProperty("target-colorspace-hint", "no");
                engine.TrySetProperty("target-trc", "srgb");
                engine.TrySetProperty("target-prim", "bt.709");
                engine.TrySetProperty("target-gamut", "auto");
                engine.TrySetProperty("target-peak", "auto");
                engine.TrySetProperty("target-contrast", "auto");
                engine.TrySetProperty("hdr-reference-white", "auto");
                engine.TrySetProperty("sub-hdr-peak", "auto");
                break;

            case HdrOutputMode.DolbyVisionTvLed:
                engine.TrySetProperty("target-colorspace-hint", "no");
                engine.TrySetProperty("target-trc", "scrgb");
                engine.TrySetProperty("target-prim", "bt.709");
                engine.TrySetProperty("target-gamut", "bt.2020");
                engine.TrySetProperty("target-peak", peak.ToString("F0", CultureInfo.InvariantCulture));
                engine.TrySetProperty("target-contrast", "inf");
                engine.TrySetProperty("hdr-reference-white", sdrWhite.ToString("F0", CultureInfo.InvariantCulture));
                engine.TrySetProperty("sub-hdr-peak", sdrWhite.ToString("F0", CultureInfo.InvariantCulture));
                break;

            case HdrOutputMode.Passthrough:
                engine.TrySetProperty("target-colorspace-hint", "yes");
                engine.TrySetProperty("target-colorspace-hint-mode", "target");
                engine.TrySetProperty("target-trc", "pq");
                engine.TrySetProperty("target-prim", "bt.2020");
                engine.TrySetProperty("target-gamut", "auto");
                engine.TrySetProperty("target-peak", peak.ToString("F0", CultureInfo.InvariantCulture));
                engine.TrySetProperty("target-contrast", "inf");
                engine.TrySetProperty("hdr-reference-white", sdrWhite.ToString("F0", CultureInfo.InvariantCulture));
                engine.TrySetProperty("sub-hdr-peak", sdrWhite.ToString("F0", CultureInfo.InvariantCulture));
                break;

            default:
                engine.TrySetProperty("target-colorspace-hint", "no");
                engine.TrySetProperty("target-trc", "srgb");
                engine.TrySetProperty("target-prim", "bt.709");
                engine.TrySetProperty("target-gamut", "auto");
                engine.TrySetProperty("target-peak", "auto");
                engine.TrySetProperty("target-contrast", "auto");
                engine.TrySetProperty("hdr-reference-white", "auto");
                engine.TrySetProperty("sub-hdr-peak", "auto");
                break;
        }

        return new HdrStatusSnapshot(display, effective, passthrough, peak, sdrWhite, reqFormat);
    }

    public static void ApplySubtitleStylePreInit(nint mpvHandle, AppSettings settings)
    {
        SetOpt(mpvHandle, "sub-font", settings.SubtitleFontFamily);
        SetOpt(mpvHandle, "sub-font-size", settings.SubtitleFontSize.ToString(CultureInfo.InvariantCulture));
        SetOpt(mpvHandle, "sub-bold", settings.SubtitleBold ? "yes" : "no");
        SetOpt(mpvHandle, "sub-color", settings.SubtitleColor);
        SetOpt(mpvHandle, "sub-border-size", settings.SubtitleBorderSize.ToString("F1", CultureInfo.InvariantCulture));
        SetOpt(mpvHandle, "sub-border-color", "#DD000000");
        SetOpt(mpvHandle, "sub-back-color", FormatSubtitleBackColor(settings.SubtitleBgOpacity));
        SetOpt(mpvHandle, "sub-pos", Math.Clamp(settings.SubtitlePosition, 50, 100).ToString(CultureInfo.InvariantCulture));
    }

    public static void ApplySubtitleStyleRuntime(MpvEngine engine, AppSettings settings)
    {
        engine.TrySetProperty("sub-font", settings.SubtitleFontFamily);
        engine.TrySetProperty("sub-font-size", settings.SubtitleFontSize.ToString(CultureInfo.InvariantCulture));
        engine.TrySetProperty("sub-bold", settings.SubtitleBold ? "yes" : "no");
        engine.TrySetProperty("sub-color", settings.SubtitleColor);
        engine.TrySetProperty("sub-border-size", settings.SubtitleBorderSize.ToString("F1", CultureInfo.InvariantCulture));
        engine.TrySetProperty("sub-border-color", "#DD000000");
        engine.TrySetProperty("sub-back-color", FormatSubtitleBackColor(settings.SubtitleBgOpacity));
        engine.TrySetProperty("sub-pos", Math.Clamp(settings.SubtitlePosition, 50, 100).ToString(CultureInfo.InvariantCulture));
    }

    private static string FormatSubtitleBackColor(double opacity)
    {
        int alpha = (int)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
        return $"#{alpha:X2}000000";
    }

    private static (HdrOutputMode Effective, bool Passthrough) ResolveEffectiveMode(HdrOutputMode requested, DisplayInfo? display)
    {
        bool winHdrOn = display?.IsHdr == true;
        return requested switch
        {
            HdrOutputMode.KeepDesktopHdr => (HdrOutputMode.KeepDesktopHdr, false),
            HdrOutputMode.DolbyVisionTvLed => (HdrOutputMode.DolbyVisionTvLed, true),
            HdrOutputMode.Passthrough => (HdrOutputMode.Passthrough, true),
            HdrOutputMode.SdrToneMap => (HdrOutputMode.SdrToneMap, false),
            HdrOutputMode.WindowsMediaFoundationDv => winHdrOn ? (HdrOutputMode.DolbyVisionTvLed, true) : (HdrOutputMode.SdrToneMap, false),
            // On Windows 11 HDR / Desktop Dolby Vision displays, Auto defaults to full-brightness scRGB 16F
            // so HDR & Dolby Vision streams get full peak luminance without dropping Desktop DV to HDR10.
            _ => winHdrOn ? (HdrOutputMode.DolbyVisionTvLed, true) : (HdrOutputMode.SdrToneMap, false)
        };
    }

    private static void SetOpt(nint mpvHandle, string name, string value)
    {
        int r = LibMpv.mpv_set_option_string(mpvHandle, name, value);
        if (r < 0)
            AppLog.Warn("HdrController", $"mpv_set_option_string({name}={value}) -> {LibMpv.ErrorString(r)}");
    }
}
