using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Power;

namespace BiliVision.Interop;

public sealed record DisplayIdentity(
    string DisplayKey,
    string FriendlyName,
    string DeviceName,
    int PhysicalWidth,
    int PhysicalHeight);

public sealed record DisplayInfo(
    string DeviceName,
    bool IsHdr,
    float MaxLuminance,
    float MaxFullFrameLuminance,
    float MinLuminance,
    uint BitsPerColor,
    float SdrWhiteNits,
    string FriendlyName = "",
    string DisplayKey = "",
    int PhysicalWidth = 0,
    int PhysicalHeight = 0,
    int ColorSpace = -1)
{
    public string BestLabel => string.IsNullOrWhiteSpace(FriendlyName) ? DeviceName : FriendlyName;

    public static unsafe DisplayIdentity? QueryIdentity(nint hwnd)
    {
        if (hwnd == 0) return null;
        HMONITOR monitor = PInvoke.MonitorFromWindow((HWND)hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (monitor == 0) return null;

        var info = new MONITORINFOEXW();
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        if (!PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info)) return null;

        string gdiName = info.szDevice.ToString();
        int physW = info.monitorInfo.rcMonitor.right - info.monitorInfo.rcMonitor.left;
        int physH = info.monitorInfo.rcMonitor.bottom - info.monitorInfo.rcMonitor.top;
        var (_, friendly, key) = QueryDisplayConfigDetails(gdiName);
        return new DisplayIdentity(key, friendly, gdiName, physW, physH);
    }

    public static unsafe DisplayInfo? Query(nint hwnd)
    {
        HMONITOR monitor = PInvoke.MonitorFromWindow((HWND)hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (monitor == 0) return null;

        var info = new MONITORINFOEXW();
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        if (!PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info)) return null;
        string gdiName = info.szDevice.ToString();
        int physW = info.monitorInfo.rcMonitor.right - info.monitorInfo.rcMonitor.left;
        int physH = info.monitorInfo.rcMonitor.bottom - info.monitorInfo.rcMonitor.top;

        void* factoryPtr;
        Guid factoryIid = IDXGIFactory1.IID_Guid;
        if (PInvoke.CreateDXGIFactory1(&factoryIid, &factoryPtr).Failed) return null;
        var factory = (IDXGIFactory1*)factoryPtr;
        try
        {
            for (uint a = 0; ; a++)
            {
                IDXGIAdapter1* adapter;
                if (factory->EnumAdapters1(a, &adapter).Failed) break;
                try
                {
                    for (uint o = 0; ; o++)
                    {
                        IDXGIOutput* output;
                        if (adapter->EnumOutputs(o, &output).Failed) break;
                        try
                        {
                            void* out6Ptr;
                            Guid out6Iid = IDXGIOutput6.IID_Guid;
                            if (output->QueryInterface(&out6Iid, &out6Ptr).Failed) continue;
                            var out6 = (IDXGIOutput6*)out6Ptr;
                            try
                            {
                                DXGI_OUTPUT_DESC1 desc;
                                try { desc = out6->GetDesc1(); }
                                catch { continue; }
                                if (desc.Monitor != monitor) continue;

                                bool hdr = desc.ColorSpace == DXGI_COLOR_SPACE_TYPE.DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020;
                                var (sdrWhite, friendly, key) = QueryDisplayConfigDetails(gdiName);
                                return new DisplayInfo(
                                    gdiName,
                                    hdr,
                                    desc.MaxLuminance,
                                    desc.MaxFullFrameLuminance,
                                    desc.MinLuminance,
                                    desc.BitsPerColor,
                                    sdrWhite,
                                    friendly,
                                    key,
                                    physW,
                                    physH,
                                    (int)desc.ColorSpace);
                            }
                            finally { out6->Release(); }
                        }
                        finally { output->Release(); }
                    }
                }
                finally { adapter->Release(); }
            }
        }
        finally { factory->Release(); }

        return null;
    }

    private static unsafe (float SdrWhiteNits, string FriendlyName, string DisplayKey) QueryDisplayConfigDetails(string gdiDeviceName)
    {
        float sdrWhite = 0;
        string friendly = string.Empty;
        string key = $"GDI:{gdiDeviceName}";

        uint pathCount, modeCount;
        if (PInvoke.GetDisplayConfigBufferSizes(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount) != WIN32_ERROR.NO_ERROR)
            return (sdrWhite, gdiDeviceName, key);

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        fixed (DISPLAYCONFIG_PATH_INFO* pp = paths)
        fixed (DISPLAYCONFIG_MODE_INFO* pm = modes)
        {
            if (PInvoke.QueryDisplayConfig(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, &pathCount, pp, &modeCount, pm, null) != WIN32_ERROR.NO_ERROR)
                return (sdrWhite, gdiDeviceName, key);
        }

        for (int i = 0; i < pathCount; i++)
        {
            var src = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
            src.header.type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
            src.header.size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME);
            src.header.adapterId = paths[i].sourceInfo.adapterId;
            src.header.id = paths[i].sourceInfo.id;
            if (PInvoke.DisplayConfigGetDeviceInfo(&src.header) != 0) continue;
            if (!string.Equals(src.viewGdiDeviceName.ToString(), gdiDeviceName, StringComparison.OrdinalIgnoreCase)) continue;

            var white = new DISPLAYCONFIG_SDR_WHITE_LEVEL();
            white.header.type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL;
            white.header.size = (uint)sizeof(DISPLAYCONFIG_SDR_WHITE_LEVEL);
            white.header.adapterId = paths[i].targetInfo.adapterId;
            white.header.id = paths[i].targetInfo.id;
            if (PInvoke.DisplayConfigGetDeviceInfo(&white.header) == 0)
                sdrWhite = white.SDRWhiteLevel / 1000f * 80f;

            var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
            target.header.type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
            target.header.size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME);
            target.header.adapterId = paths[i].targetInfo.adapterId;
            target.header.id = paths[i].targetInfo.id;
            if (PInvoke.DisplayConfigGetDeviceInfo(&target.header) == 0)
            {
                friendly = target.monitorFriendlyDeviceName.ToString().Trim();
                ushort mfg = target.edidManufactureId;
                ushort prod = target.edidProductCodeId;
                if (mfg != 0 || prod != 0)
                {
                    key = string.IsNullOrWhiteSpace(friendly)
                        ? $"EDID:{mfg:X4}-{prod:X4}"
                        : $"EDID:{mfg:X4}-{prod:X4}:{friendly}";
                }
                else if (!string.IsNullOrWhiteSpace(friendly))
                {
                    key = $"NAME:{friendly}";
                }
            }
            break;
        }

        if (string.IsNullOrWhiteSpace(friendly))
            friendly = gdiDeviceName;

        return (sdrWhite, friendly, key);
    }

    public static void SetKeepScreenOn(bool keepOn)
    {
        var flags = EXECUTION_STATE.ES_CONTINUOUS;
        if (keepOn)
            flags |= EXECUTION_STATE.ES_DISPLAY_REQUIRED | EXECUTION_STATE.ES_SYSTEM_REQUIRED;
        PInvoke.SetThreadExecutionState(flags);
    }
}
