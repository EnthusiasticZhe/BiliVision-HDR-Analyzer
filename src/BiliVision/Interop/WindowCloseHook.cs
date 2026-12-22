using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BiliVision.Interop;

/// <summary>
/// Native AOT-safe Win32 window subclass that guarantees WM_CLOSE / SC_CLOSE always triggers
/// application shutdown even if WinUI 3's AppWindow.Closing or Window.Closed fails to fire.
/// </summary>
internal static unsafe partial class WindowCloseHook
{
    private const uint WmClose = 0x0010;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmSysCommand = 0x0112;
    private const nuint ScClose = 0xF060;
    private const nuint SubclassId = 0x4256_434C; // "BVCL"
    private const int SwHide = 0;

    private static Action<string>? _onCloseRequested;
    private static Action? _onDisplayChanged;

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(
        nint hWnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass,
        nuint dwRefData);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(
        nint hWnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

    public static void Attach(nint hwnd, Action<string> onCloseRequested, Action? onDisplayChanged = null)
    {
        if (hwnd == 0) return;
        _onCloseRequested = onCloseRequested;
        _onDisplayChanged = onDisplayChanged;
        if (!SetWindowSubclass(hwnd, &SubclassProc, SubclassId, 0))
            AppLog.Warn("WindowCloseHook", $"SetWindowSubclass failed for hwnd=0x{hwnd:X}");
    }

    public static void HideWindow(nint hwnd)
    {
        if (hwnd != 0)
            ShowWindow(hwnd, SwHide);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint SubclassProc(
        nint hWnd,
        uint uMsg,
        nuint wParam,
        nint lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        if (uMsg == WmNcDestroy)
        {
            RemoveWindowSubclass(hWnd, &SubclassProc, SubclassId);
            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }

        if (uMsg == WmClose)
        {
            nint res = DefSubclassProc(hWnd, uMsg, wParam, lParam);
            try { _onCloseRequested?.Invoke("WM_CLOSE"); } catch { }
            return res;
        }

        if (uMsg == WmDisplayChange)
        {
            nint res = DefSubclassProc(hWnd, uMsg, wParam, lParam);
            try { _onDisplayChanged?.Invoke(); } catch { }
            return res;
        }

        if (uMsg == WmSysCommand && (wParam & 0xFFF0) == ScClose)
        {
            nint res = DefSubclassProc(hWnd, uMsg, wParam, lParam);
            try { _onCloseRequested?.Invoke("SC_CLOSE"); } catch { }
            return res;
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }
}
