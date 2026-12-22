using System.Runtime.InteropServices;

namespace BiliVision.Interop;

[Flags]
internal enum XInputButtons : ushort
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000
}

[StructLayout(LayoutKind.Sequential)]
internal struct XInputGamepad
{
    public ushort Buttons;
    public byte LeftTrigger;
    public byte RightTrigger;
    public short ThumbLX;
    public short ThumbLY;
    public short ThumbRX;
    public short ThumbRY;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XInputState
{
    public uint PacketNumber;
    public XInputGamepad Gamepad;
}

internal static partial class XInputInterop
{
    private const uint ErrorSuccess = 0;
    private static bool _dllUnavailable;

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static partial uint XInputGetStateNative(uint dwUserIndex, out XInputState pState);

    [LibraryImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static partial nint GetForegroundWindowNative();

    [LibraryImport("user32.dll", EntryPoint = "ShowWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowNative(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll", EntryPoint = "IsZoomed")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomedNative(nint hWnd);

    private const int SwMaximize = 3;
    private const int SwRestore = 9;

    public static bool IsWindowForeground(nint hwnd)
        => hwnd != 0 && GetForegroundWindowNative() == hwnd;

    public static bool ToggleWindowMaximize(nint hwnd)
    {
        if (hwnd == 0) return false;
        bool wasMaximized = IsZoomedNative(hwnd);
        ShowWindowNative(hwnd, wasMaximized ? SwRestore : SwMaximize);
        return !wasMaximized;
    }

    public static bool TryGetState(uint slot, out XInputState state)
    {
        state = default;
        if (_dllUnavailable || slot >= 4) return false;

        try
        {
            return XInputGetStateNative(slot, out state) == ErrorSuccess;
        }
        catch (DllNotFoundException)
        {
            _dllUnavailable = true;
            AppLog.Warn("XInput", "xinput1_4.dll not available; Xbox gamepad support disabled.");
        }
        catch (EntryPointNotFoundException)
        {
            _dllUnavailable = true;
        }
        return false;
    }

    public static bool TryGetFirstConnectedState(out XInputState state, out uint slot)
    {
        state = default;
        slot = 0;
        if (_dllUnavailable) return false;

        try
        {
            for (uint i = 0; i < 4; i++)
            {
                if (XInputGetStateNative(i, out state) == ErrorSuccess)
                {
                    slot = i;
                    return true;
                }
            }
        }
        catch (DllNotFoundException)
        {
            _dllUnavailable = true;
            AppLog.Warn("XInput", "xinput1_4.dll not available; Xbox gamepad support disabled.");
        }
        catch (EntryPointNotFoundException)
        {
            _dllUnavailable = true;
        }
        return false;
    }
}
