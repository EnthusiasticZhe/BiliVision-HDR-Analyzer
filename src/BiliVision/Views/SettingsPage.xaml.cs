using System.Globalization;
using BiliVision.Core.Settings;
using BiliVision.Interop;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;

namespace BiliVision.Views;

public sealed partial class SettingsPage : Page
{
    private void MfInspect_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Settings.Current.MfInspectOnly = MfInspect.IsChecked == true;
        AppServices.Settings.Save();
    }

    private async void LocalMf_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWin!.Hwnd);
            picker.FileTypeFilter.Add(".mp4");
            var file = await picker.PickSingleFileAsync();
            if (file != null && IsLoaded) App.MainWin.NavigateToPlayer(new PlayerNavigationArgs { Title = file.Name, LocalMfFile = file.Path });
        }
        catch (Exception ex) { MfMessage.Text = ex.Message; MfMessage.Visibility = Visibility.Visible; }
    }
    private async void MfLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Player.MfTraceLog.Folder);
            var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(Player.MfTraceLog.Folder);
            await Windows.System.Launcher.LaunchFolderAsync(folder);
        }
        catch (Exception ex) { MfMessage.Text = ex.Message; MfMessage.Visibility = Visibility.Visible; }
    }

    private bool _initializing = true;
    public UiScaleService UiScale => UiScaleService.Current;

    public SettingsPage()
    {
        InitializeComponent();
        BiliVision.Controls.SmoothScrollHelper.Attach(SettingsScrollViewer);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DisplayProfileService.Current.DisplayProfileSwitched += OnDisplayProfileSwitched;
        nint hwnd = App.MainWin?.Hwnd ?? 0;
        if (hwnd != 0)
            DisplayProfileService.Current.RefreshForWindow(hwnd);
        LoadSettingsIntoUi();
        UpdateDisplayProfileBanner();
        ProbeDisplay();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        DisplayProfileService.Current.DisplayProfileSwitched -= OnDisplayProfileSwitched;
    }

    private void OnDisplayProfileSwitched(DisplayProfileSwitchArgs args)
    {
        LoadSettingsIntoUi();
        UpdateDisplayProfileBanner();
        ProbeDisplay();
    }

    private void UpdateDisplayProfileBanner()
    {
        var s = AppServices.Settings.Current;
        string displayLabel = DisplayProfileService.Current.CurrentDisplayLabel;
        string hdrLabel = s.HdrOutputMode switch
        {
            HdrOutputMode.KeepDesktopHdr => "兼容杜比",
            HdrOutputMode.DolbyVisionTvLed => "满血scRGB",
            HdrOutputMode.WindowsMediaFoundationDv => "原生 MF 亮度分析",
            HdrOutputMode.Passthrough => "HDR10",
            HdrOutputMode.SdrToneMap => "SDR",
            _ => "自动"
        };
        string peakPart = s.HdrTargetPeakOverride > 0 ? $" · 峰值 {s.HdrTargetPeakOverride} nits" : string.Empty;
        int savedCount = s.DisplayProfiles?.Count ?? 0;
        ActiveDisplayProfileTitle.Text = $"当前屏幕专属配置：{displayLabel}（已记住 {Math.Max(1, savedCount)} 块屏幕）";
        ActiveDisplayProfileSummary.Text =
            $"当前生效：缩放 {s.UiScalePercent}% · 弹幕 {s.DanmakuFontSize}px · 字幕 {s.SubtitleFontSize} · HDR {hdrLabel}{peakPart}（拖到另一块屏幕或 Win+P 切屏时自动切换）";
    }

    private void LoadSettingsIntoUi()
    {
        _initializing = true;
        var s = AppServices.Settings.Current;
        SelectComboByTag(UiScaleCombo, AppSettings.NormalizeUiScalePercent(s.UiScalePercent).ToString());
        SelectComboByTag(HdrModeCombo, s.HdrOutputMode.ToString());
        SelectComboByTag(HdrPeakCombo, AppSettings.NormalizeHdrTargetPeakOverride(s.HdrTargetPeakOverride).ToString());
        SelectComboByTag(ToneMapCombo, s.ToneMappingCurve);
        PreferDvHdrSwitch.IsOn = s.PreferDolbyVisionAndHdr;
        MfInspect.IsChecked = s.MfInspectOnly;
        VisionMpvPathBox.Text = s.VisionMpvPath;
        AutoVisionMpvSwitch.IsOn = s.AutoLaunchVisionMpvForDv;

        SelectComboByTag(PreferredQnCombo, s.PreferredQn.ToString());
        SelectComboByTag(PreferredCodecCombo, s.PreferredCodec.ToString());
        SelectComboByTag(PreferredAudioCombo, s.PreferredAudio.ToString());
        SelectComboByTag(HwdecCombo, s.HardwareDecoding);
        SpdifSwitch.IsOn = s.AudioSpdifPassthrough;
        AudioExclusiveSwitch.IsOn = s.AudioExclusive;

        DanmakuDefaultSwitch.IsOn = s.DanmakuEnabled;
        SelectComboByTag(DmStrokeCombo, s.DanmakuStroke.ToString());
        SelectComboByTag(DmFontCombo, s.DanmakuFontFamily);
        DmBoldSwitch.IsOn = s.DanmakuBold;
        DmFontSlider.Value = s.DanmakuFontSize;
        DmFontValueText.Text = $"{s.DanmakuFontSize}px";
        DmOpacitySlider.Value = s.DanmakuOpacity;
        SelectComboByTag(DmAreaCombo, s.DanmakuArea.ToString("0.##", CultureInfo.InvariantCulture));
        DmSpeedSlider.Value = s.DanmakuSpeed;

        SubDefaultSwitch.IsOn = s.SubtitlesEnabledByDefault;
        SelectComboByTag(SubFontCombo, s.SubtitleFontFamily);
        SelectComboByTag(SubColorCombo, s.SubtitleColor);
        SubBoldSwitch.IsOn = s.SubtitleBold;
        SubSizeSlider.Value = s.SubtitleFontSize;
        SubSizeValueText.Text = $"{s.SubtitleFontSize}";
        SubBorderSlider.Value = s.SubtitleBorderSize;
        SubBgSlider.Value = s.SubtitleBgOpacity;
        SubPosSlider.Value = s.SubtitlePosition;

        _initializing = false;
    }

    private void ProbeDisplay()
    {
        nint hwnd = App.MainWin?.Hwnd ?? 0;
        if (hwnd == 0) return;
        var info = DisplayInfo.Query(hwnd);
        if (info is null)
        {
            DisplaySummaryText.Text = "未能获取到显示器 DXGI 信息。";
            return;
        }
        string hdrState = info.IsHdr ? "已开启 HDR / 杜比视界容器 (BT.2020 / ST.2084 PQ)" : "SDR 模式 (Windows HDR 未开启)";
        string resPart = info.PhysicalWidth > 0 && info.PhysicalHeight > 0 ? $" ({info.PhysicalWidth}×{info.PhysicalHeight})" : string.Empty;
        DisplaySummaryText.Text =
            $"屏幕：{info.BestLabel}{resPart} [{info.DeviceName}]  |  输出状态：{hdrState}  |  色深：{info.BitsPerColor}-bit\n" +
            $"峰值亮度：{info.MaxLuminance:F0} nits  |  全屏持续亮度：{info.MaxFullFrameLuminance:F0} nits  |  SDR 白点：{info.SdrWhiteNits:F0} nits";
        HdrPeakAutoItem.Content = info.IsHdr && info.MaxLuminance > 0
            ? $"自动 (跟随 EDID {info.MaxLuminance:F0} nits)"
            : "自动 (跟随显示器 EDID)";
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void RefreshDisplay_Click(object sender, RoutedEventArgs e)
    {
        nint hwnd = App.MainWin?.Hwnd ?? 0;
        if (hwnd != 0)
            DisplayProfileService.Current.RefreshForWindow(hwnd);
        UpdateDisplayProfileBanner();
        ProbeDisplay();
    }

    private void UiScaleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || UiScaleCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (int.TryParse(tag, out int pct))
        {
            UiScaleService.Current.SetScalePercent(pct, save: true);
            UpdateDisplayProfileBanner();
        }
    }

    private void HdrModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || HdrModeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (Enum.TryParse<HdrOutputMode>(tag, out var mode))
        {
            AppServices.Settings.Current.HdrOutputMode = mode;
            AppServices.Settings.Save();
            UpdateDisplayProfileBanner();
        }
    }

    private void HdrPeakCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || HdrPeakCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (int.TryParse(tag, out int peak))
        {
            AppServices.Settings.Current.HdrTargetPeakOverride = AppSettings.NormalizeHdrTargetPeakOverride(peak);
            AppServices.Settings.Save();
            UpdateDisplayProfileBanner();
        }
    }

    private void ToneMapCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || ToneMapCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        AppServices.Settings.Current.ToneMappingCurve = tag;
        AppServices.Settings.Save();
    }

    private void PreferDvHdrSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.PreferDolbyVisionAndHdr = PreferDvHdrSwitch.IsOn;
        AppServices.Settings.Save();
    }

    private void VisionMpvPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.VisionMpvPath = VisionMpvPathBox.Text.Trim();
        AppServices.Settings.Save();
    }

    private void AutoDetectVisionMpv_Click(object sender, RoutedEventArgs e)
    {
        string? found = PlayerPage.TryAutoDetectVisionMpv();
        if (!string.IsNullOrWhiteSpace(found))
        {
            VisionMpvPathBox.Text = found;
            AppServices.Settings.Current.VisionMpvPath = found;
            AppServices.Settings.Save();
        }
    }

    private void AutoVisionMpvSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.AutoLaunchVisionMpvForDv = AutoVisionMpvSwitch.IsOn;
        AppServices.Settings.Save();
    }

    private void PreferredQnCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || PreferredQnCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (int.TryParse(tag, out int qn)) { AppServices.Settings.Current.PreferredQn = qn; AppServices.Settings.Save(); }
    }

    private void PreferredCodecCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || PreferredCodecCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (Enum.TryParse<VideoCodecPreference>(tag, out var codec)) { AppServices.Settings.Current.PreferredCodec = codec; AppServices.Settings.Save(); }
    }

    private void PreferredAudioCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || PreferredAudioCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (Enum.TryParse<AudioQualityPreference>(tag, out var aud)) { AppServices.Settings.Current.PreferredAudio = aud; AppServices.Settings.Save(); }
    }

    private void HwdecCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || HwdecCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        AppServices.Settings.Current.HardwareDecoding = tag;
        AppServices.Settings.Save();
    }

    private void SpdifSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.AudioSpdifPassthrough = SpdifSwitch.IsOn;
        AppServices.Settings.Save();
    }

    private void AudioExclusiveSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.AudioExclusive = AudioExclusiveSwitch.IsOn;
        AppServices.Settings.Save();
    }

    private void DanmakuDefaultSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.DanmakuEnabled = DanmakuDefaultSwitch.IsOn;
        AppServices.Settings.Save();
    }

    private void DmStrokeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || DmStrokeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (Enum.TryParse<DanmakuStrokeStyle>(tag, out var st)) { AppServices.Settings.Current.DanmakuStroke = st; AppServices.Settings.Save(); }
    }

    private void DmFontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || DmFontCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        AppServices.Settings.Current.DanmakuFontFamily = tag;
        AppServices.Settings.Save();
    }

    private void DmBoldSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.DanmakuBold = DmBoldSwitch.IsOn;
        AppServices.Settings.Save();
    }

    private void DmFontSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        int size = AppSettings.NormalizeDanmakuFontSize((int)Math.Round(e.NewValue));
        DmFontValueText.Text = $"{size}px";
        if (_initializing) return;
        AppServices.Settings.Current.DanmakuFontSize = size;
        AppServices.Settings.Save();
        UpdateDisplayProfileBanner();
    }

    private void DmOpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.DanmakuOpacity = e.NewValue;
        AppServices.Settings.Save();
    }

    private void DmAreaCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || DmAreaCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (double.TryParse(tag, CultureInfo.InvariantCulture, out double area)) { AppServices.Settings.Current.DanmakuArea = area; AppServices.Settings.Save(); }
    }

    private void DmSpeedSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.DanmakuSpeed = e.NewValue;
        AppServices.Settings.Save();
    }

    private void SubDefaultSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.SubtitlesEnabledByDefault = SubDefaultSwitch.IsOn;
        AppServices.Settings.Save();
    }

    private void SubFontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || SubFontCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        AppServices.Settings.Current.SubtitleFontFamily = tag;
        AppServices.Settings.Save();
    }

    private void SubColorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || SubColorCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        AppServices.Settings.Current.SubtitleColor = tag;
        AppServices.Settings.Save();
    }

    private void SubBoldSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.SubtitleBold = SubBoldSwitch.IsOn;
        AppServices.Settings.Save();
    }

    private void SubSizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        int size = AppSettings.NormalizeSubtitleFontSize((int)Math.Round(e.NewValue));
        SubSizeValueText.Text = $"{size}";
        if (_initializing) return;
        AppServices.Settings.Current.SubtitleFontSize = size;
        AppServices.Settings.Save();
        UpdateDisplayProfileBanner();
    }

    private void SubBorderSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.SubtitleBorderSize = e.NewValue;
        AppServices.Settings.Save();
    }

    private void SubBgSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.SubtitleBgOpacity = e.NewValue;
        AppServices.Settings.Save();
    }

    private void SubPosSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Settings.Current.SubtitlePosition = (int)e.NewValue;
        AppServices.Settings.Save();
    }
}
