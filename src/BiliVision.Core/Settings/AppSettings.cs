using System.Text.Json;
using System.Text.Json.Serialization;
using BiliVision.Core.Models;

namespace BiliVision.Core.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<HdrOutputMode>))]
public enum HdrOutputMode
{
    Auto = 0,
    Passthrough = 1,
    SdrToneMap = 2,
    KeepDesktopHdr = 3,
    DolbyVisionTvLed = 4,
    WindowsMediaFoundationDv = 5
}

[JsonConverter(typeof(JsonStringEnumConverter<VideoCodecPreference>))]
public enum VideoCodecPreference
{
    Hevc = 12,
    Av1 = 13,
    Avc = 7
}

[JsonConverter(typeof(JsonStringEnumConverter<AudioQualityPreference>))]
public enum AudioQualityPreference
{
    DolbyAtmos = 30250,
    HiResFlac = 30251,
    High192K = 30280,
    Standard132K = 30232
}

[JsonConverter(typeof(JsonStringEnumConverter<DanmakuStrokeStyle>))]
public enum DanmakuStrokeStyle
{
    Outline = 0,
    Shadow = 1,
    None = 2
}

public sealed class AppSettings
{
    // Display & HDR / Dolby Vision
    public HdrOutputMode HdrOutputMode { get; set; } = HdrOutputMode.Auto;
    // Optional peak luminance override in nits (0 = Auto EDID; 1000/1500/2000/3000/4000)
    public int HdrTargetPeakOverride { get; set; } = 0;
    public string ToneMappingCurve { get; set; } = "spline";
    public bool MfInspectOnly { get; set; }
    public bool PreferDolbyVisionAndHdr { get; set; } = true;
    public bool PromptFullscreenForDvHdr { get; set; } = true;
    public string VisionMpvPath { get; set; } = string.Empty;
    public bool AutoLaunchVisionMpvForDv { get; set; } = false;

    // Stream & Decoding
    public int PreferredQn { get; set; } = 126; // 126 = Dolby Vision, 125 = HDR, 120 = 4K
    public VideoCodecPreference PreferredCodec { get; set; } = VideoCodecPreference.Hevc;
    public AudioQualityPreference PreferredAudio { get; set; } = AudioQualityPreference.DolbyAtmos;
    public string HardwareDecoding { get; set; } = "auto-safe";
    public bool AudioSpdifPassthrough { get; set; } = false;
    public bool AudioExclusive { get; set; } = false;

    // Player & Danmaku (defaults modeled on Bilibili official Web/Desktop style)
    public bool DanmakuEnabled { get; set; } = true;
    public double DanmakuOpacity { get; set; } = 0.90;
    public int DanmakuFontSize { get; set; } = 24;
    public double DanmakuArea { get; set; } = 0.50;
    public double DanmakuSpeed { get; set; } = 1.0;
    public DanmakuStrokeStyle DanmakuStroke { get; set; } = DanmakuStrokeStyle.Outline;
    public string DanmakuFontFamily { get; set; } = "Microsoft YaHei UI";
    public bool DanmakuBold { get; set; } = true;

    // Subtitles
    public bool SubtitlesEnabledByDefault { get; set; } = true;
    public string SubtitleFontFamily { get; set; } = "Microsoft YaHei UI";
    public int SubtitleFontSize { get; set; } = 48;
    public bool SubtitleBold { get; set; } = true;
    public string SubtitleColor { get; set; } = "#FFFFFFFF";
    public double SubtitleBorderSize { get; set; } = 2.5;
    public double SubtitleBgOpacity { get; set; } = 0.35;
    public int SubtitlePosition { get; set; } = 94;

    public double Volume { get; set; } = 80;
    public double PlaybackSpeed { get; set; } = 1.0;

    // 4K TV / Couch UI Scale (100, 125, 150, 175)
    public int UiScalePercent { get; set; } = 100;

    // Per-monitor automatic profiles (keyed by hardware EDID / display key).
    // Each display independently remembers: UiScalePercent, DanmakuFontSize, SubtitleFontSize, HdrOutputMode.
    public Dictionary<string, DisplayProfile> DisplayProfiles { get; set; } = new(StringComparer.Ordinal);

    // Recent search keywords (newest first, up to 20 entries)
    public List<string> SearchHistory { get; set; } = [];

    public const int MaxSearchHistoryItems = 20;

    public const int MinDanmakuFontSize = 14;
    public const int MaxDanmakuFontSize = 64;
    public const int MinSubtitleFontSize = 28;
    public const int MaxSubtitleFontSize = 72;

    public static int NormalizeUiScalePercent(int value) => value switch
    {
        <= 112 => 100,
        <= 137 => 125,
        <= 162 => 150,
        _ => 175
    };

    public static int NormalizeDanmakuFontSize(int value) =>
        Math.Clamp(value, MinDanmakuFontSize, MaxDanmakuFontSize);

    public static int NormalizeSubtitleFontSize(int value) =>
        Math.Clamp(value, MinSubtitleFontSize, MaxSubtitleFontSize);

    public static int NormalizeHdrTargetPeakOverride(int value) => value switch
    {
        <= 0 => 0,
        <= 1250 => 1000,
        <= 1750 => 1500,
        <= 2500 => 2000,
        <= 3500 => 3000,
        _ => 4000
    };
}

public sealed class DisplayProfile
{
    public string DisplayName { get; set; } = string.Empty;
    public int UiScalePercent { get; set; } = 100;
    public int DanmakuFontSize { get; set; } = 24;
    public int SubtitleFontSize { get; set; } = 48;
    public HdrOutputMode HdrOutputMode { get; set; } = HdrOutputMode.Auto;
    public int HdrTargetPeakOverride { get; set; } = 0;

    public void Normalize()
    {
        UiScalePercent = AppSettings.NormalizeUiScalePercent(UiScalePercent);
        DanmakuFontSize = AppSettings.NormalizeDanmakuFontSize(DanmakuFontSize);
        SubtitleFontSize = AppSettings.NormalizeSubtitleFontSize(SubtitleFontSize);
        HdrTargetPeakOverride = AppSettings.NormalizeHdrTargetPeakOverride(HdrTargetPeakOverride);
    }

    public DisplayProfile Clone() => new()
    {
        DisplayName = DisplayName,
        UiScalePercent = UiScalePercent,
        DanmakuFontSize = DanmakuFontSize,
        SubtitleFontSize = SubtitleFontSize,
        HdrOutputMode = HdrOutputMode,
        HdrTargetPeakOverride = HdrTargetPeakOverride
    };
}

public sealed class SettingsStore
{
    private readonly Lock _lock = new();
    private readonly string _filePath;
    private string? _activeDisplayKey;
    public AppSettings Current { get; private set; } = new();

    public string? ActiveDisplayKey
    {
        get
        {
            lock (_lock) return _activeDisplayKey;
        }
    }

    public string ActiveDisplayName
    {
        get
        {
            lock (_lock)
            {
                if (!string.IsNullOrWhiteSpace(_activeDisplayKey) &&
                    Current.DisplayProfiles is not null &&
                    Current.DisplayProfiles.TryGetValue(_activeDisplayKey, out var profile))
                {
                    return profile.DisplayName;
                }
                return string.Empty;
            }
        }
    }

    public SettingsStore(string? filePath = null)
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BiliVision.HDRAnalyzer");
        _filePath = filePath ?? Path.Combine(dir, "settings.json");
        Load();
    }

    /// <summary>
    /// Switches the active display profile to the given monitor key.
    /// If this display has been seen before, its 4 per-display settings are loaded into Current.
    /// If it is new, a profile is created seeded from Current's 4 settings so existing preferences migrate smoothly.
    /// </summary>
    public DisplayProfile ActivateDisplayProfile(string displayKey, string friendlyName, out bool isNewProfile)
    {
        if (string.IsNullOrWhiteSpace(displayKey))
            displayKey = "DEFAULT";

        bool shouldSave = false;
        DisplayProfile result;
        lock (_lock)
        {
            Current.DisplayProfiles ??= new(StringComparer.Ordinal);

            if (!string.IsNullOrWhiteSpace(_activeDisplayKey) &&
                !string.Equals(_activeDisplayKey, displayKey, StringComparison.Ordinal))
            {
                SyncActiveDisplayProfileLocked();
            }

            if (Current.DisplayProfiles.TryGetValue(displayKey, out var existing))
            {
                isNewProfile = false;
                existing.Normalize();
                if (!string.IsNullOrWhiteSpace(friendlyName) &&
                    !string.Equals(existing.DisplayName, friendlyName, StringComparison.Ordinal))
                {
                    existing.DisplayName = friendlyName;
                    shouldSave = true;
                }
                result = existing;
            }
            else
            {
                isNewProfile = true;
                result = new DisplayProfile
                {
                    DisplayName = friendlyName ?? string.Empty,
                    UiScalePercent = AppSettings.NormalizeUiScalePercent(Current.UiScalePercent),
                    DanmakuFontSize = AppSettings.NormalizeDanmakuFontSize(Current.DanmakuFontSize),
                    SubtitleFontSize = AppSettings.NormalizeSubtitleFontSize(Current.SubtitleFontSize),
                    HdrOutputMode = Current.HdrOutputMode,
                    HdrTargetPeakOverride = AppSettings.NormalizeHdrTargetPeakOverride(Current.HdrTargetPeakOverride)
                };
                Current.DisplayProfiles[displayKey] = result;
                shouldSave = true;
            }

            bool currentChanged =
                Current.UiScalePercent != result.UiScalePercent ||
                Current.DanmakuFontSize != result.DanmakuFontSize ||
                Current.SubtitleFontSize != result.SubtitleFontSize ||
                Current.HdrOutputMode != result.HdrOutputMode ||
                Current.HdrTargetPeakOverride != result.HdrTargetPeakOverride;

            Current.UiScalePercent = result.UiScalePercent;
            Current.DanmakuFontSize = result.DanmakuFontSize;
            Current.SubtitleFontSize = result.SubtitleFontSize;
            Current.HdrOutputMode = result.HdrOutputMode;
            Current.HdrTargetPeakOverride = result.HdrTargetPeakOverride;
            _activeDisplayKey = displayKey;

            if (shouldSave || currentChanged)
            {
                SaveLocked();
            }

            return result.Clone();
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            SyncActiveDisplayProfileLocked();
            SaveLocked();
        }
    }

    public void AddSearchHistory(string keyword)
    {
        string trimmed = keyword?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed)) return;
        lock (_lock)
        {
            Current.SearchHistory ??= [];
            Current.SearchHistory.RemoveAll(h => string.Equals(h, trimmed, StringComparison.OrdinalIgnoreCase));
            Current.SearchHistory.Insert(0, trimmed);
            if (Current.SearchHistory.Count > AppSettings.MaxSearchHistoryItems)
                Current.SearchHistory.RemoveRange(AppSettings.MaxSearchHistoryItems, Current.SearchHistory.Count - AppSettings.MaxSearchHistoryItems);
            SyncActiveDisplayProfileLocked();
            SaveLocked();
        }
    }

    public void RemoveSearchHistory(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return;
        lock (_lock)
        {
            Current.SearchHistory ??= [];
            if (Current.SearchHistory.RemoveAll(h => string.Equals(h, keyword, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                SyncActiveDisplayProfileLocked();
                SaveLocked();
            }
        }
    }

    public void ClearSearchHistory()
    {
        lock (_lock)
        {
            Current.SearchHistory ??= [];
            if (Current.SearchHistory.Count > 0)
            {
                Current.SearchHistory.Clear();
                SyncActiveDisplayProfileLocked();
                SaveLocked();
            }
        }
    }

    private void SyncActiveDisplayProfileLocked()
    {
        Current.UiScalePercent = AppSettings.NormalizeUiScalePercent(Current.UiScalePercent);
        Current.DanmakuFontSize = AppSettings.NormalizeDanmakuFontSize(Current.DanmakuFontSize);
        Current.SubtitleFontSize = AppSettings.NormalizeSubtitleFontSize(Current.SubtitleFontSize);
        Current.HdrTargetPeakOverride = AppSettings.NormalizeHdrTargetPeakOverride(Current.HdrTargetPeakOverride);

        if (string.IsNullOrWhiteSpace(_activeDisplayKey))
            return;

        Current.DisplayProfiles ??= new(StringComparer.Ordinal);
        if (!Current.DisplayProfiles.TryGetValue(_activeDisplayKey, out var profile))
        {
            profile = new DisplayProfile();
            Current.DisplayProfiles[_activeDisplayKey] = profile;
        }

        profile.UiScalePercent = Current.UiScalePercent;
        profile.DanmakuFontSize = Current.DanmakuFontSize;
        profile.SubtitleFontSize = Current.SubtitleFontSize;
        profile.HdrOutputMode = Current.HdrOutputMode;
        profile.HdrTargetPeakOverride = Current.HdrTargetPeakOverride;
    }

    private void SaveLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(Current, BiliJsonContext.Default.AppSettings);
            File.WriteAllText(_filePath, json);
        }
        catch
        {
            // Ignore transient IO failures.
        }
    }

    private void Load()
    {
        bool healed = false;
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_filePath)) return;
                string json = File.ReadAllText(_filePath);
                var loaded = JsonSerializer.Deserialize(json, BiliJsonContext.Default.AppSettings);
                if (loaded is not null)
                {
                    bool float32ClampOpacity = Math.Abs(loaded.DanmakuOpacity - (double)0.2f) < 1e-6;
                    if ((float32ClampOpacity && loaded.DanmakuSpeed <= 0.505) ||
                        (loaded.DanmakuOpacity <= 0.205 && loaded.DanmakuFontSize == 16 && loaded.DanmakuSpeed <= 0.505))
                    {
                        loaded.DanmakuOpacity = 0.90;
                        if (loaded.DanmakuFontSize == 16)
                            loaded.DanmakuFontSize = 24;
                        loaded.DanmakuSpeed = 1.0;
                        healed = true;
                    }
                    if (loaded.SubtitleFontSize == 28 && loaded.SubtitlePosition == 60)
                    {
                        loaded.SubtitleFontSize = 48;
                        loaded.SubtitlePosition = 94;
                        healed = true;
                    }
                    if (Math.Abs(loaded.PlaybackSpeed - 1.0) > 0.001)
                    {
                        // Always start a fresh session at 1.0x so an accidental speed tap (e.g. gamepad LB)
                        // never traps future sessions in slow-motion + scaletempo/bitstream distortion.
                        loaded.PlaybackSpeed = 1.0;
                        healed = true;
                    }
                    int normalizedScale = AppSettings.NormalizeUiScalePercent(loaded.UiScalePercent);
                    if (loaded.UiScalePercent != normalizedScale)
                    {
                        loaded.UiScalePercent = normalizedScale;
                        healed = true;
                    }
                    int normalizedDm = AppSettings.NormalizeDanmakuFontSize(loaded.DanmakuFontSize);
                    if (loaded.DanmakuFontSize != normalizedDm)
                    {
                        loaded.DanmakuFontSize = normalizedDm;
                        healed = true;
                    }
                    int normalizedSub = AppSettings.NormalizeSubtitleFontSize(loaded.SubtitleFontSize);
                    if (loaded.SubtitleFontSize != normalizedSub)
                    {
                        loaded.SubtitleFontSize = normalizedSub;
                        healed = true;
                    }
                    int normalizedPeak = AppSettings.NormalizeHdrTargetPeakOverride(loaded.HdrTargetPeakOverride);
                    if (loaded.HdrTargetPeakOverride != normalizedPeak)
                    {
                        loaded.HdrTargetPeakOverride = normalizedPeak;
                        healed = true;
                    }
                    loaded.DisplayProfiles ??= new(StringComparer.Ordinal);
                    loaded.SearchHistory ??= [];
                    if (loaded.SearchHistory.Count > AppSettings.MaxSearchHistoryItems)
                    {
                        loaded.SearchHistory.RemoveRange(AppSettings.MaxSearchHistoryItems, loaded.SearchHistory.Count - AppSettings.MaxSearchHistoryItems);
                        healed = true;
                    }
                    foreach (var profile in loaded.DisplayProfiles.Values)
                    {
                        if (profile is null) continue;
                        int oldScale = profile.UiScalePercent;
                        int oldDm = profile.DanmakuFontSize;
                        int oldSub = profile.SubtitleFontSize;
                        int oldPeak = profile.HdrTargetPeakOverride;
                        profile.Normalize();
                        if (profile.UiScalePercent != oldScale ||
                            profile.DanmakuFontSize != oldDm ||
                            profile.SubtitleFontSize != oldSub ||
                            profile.HdrTargetPeakOverride != oldPeak)
                        {
                            healed = true;
                        }
                    }
                    Current = loaded;
                }
            }
            catch
            {
                Current = new();
            }
        }
        if (healed)
            Save();
    }
}
