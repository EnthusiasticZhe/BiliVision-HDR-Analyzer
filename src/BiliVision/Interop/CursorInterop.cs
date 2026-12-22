using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using WinRT;

namespace BiliVision.Interop;

/// <summary>
/// Creates a cached transparent WinUI 3 InputCursor AND applies immediate Win32 SetCursor
/// updates so hiding the cursor in fullscreen takes visual effect immediately even while
/// the mouse is completely stationary.
/// </summary>
internal static unsafe partial class CursorInterop
{
    // IInputCursorStaticsInterop from Microsoft.UI.Input.InputCursor.Interop.h
    private static readonly Guid IID_IInputCursorStaticsInterop = new("ac6f5065-90c4-46ce-beb7-05e138e54117");

    private const int SmCxCursor = 13;
    private const int SmCyCursor = 14;
    private const nint IdcArrow = 32512;

    private static InputCursor? _hiddenCursor;
    private static nint _hiddenHCursor;
    private static bool _initAttempted;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(nint lpModuleName);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    private static partial nint CreateCursor(
        nint hInst,
        int xHotSpot,
        int yHotSpot,
        int nWidth,
        int nHeight,
        byte* pvANDPlane,
        byte* pvXORPlane);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyCursor(nint hCursor);

    [LibraryImport("user32.dll")]
    private static partial nint SetCursor(nint hCursor);

    [LibraryImport("user32.dll")]
    private static partial nint LoadCursorW(nint hInstance, nint lpCursorName);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT lpPoint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hWnd, out RECT lpRect);

    public static bool IsCursorInsideWindow(nint hwnd)
    {
        if (hwnd == 0) return false;
        if (!GetCursorPos(out var pt) || !GetWindowRect(hwnd, out var rc)) return false;
        return pt.X >= rc.Left && pt.X < rc.Right && pt.Y >= rc.Top && pt.Y < rc.Bottom;
    }

    /// <summary>
    /// Immediately updates the live Win32 cursor on the UI thread when the cursor is inside our
    /// foreground window (so hiding works without waiting for a WM_MOUSEMOVE / WM_SETCURSOR).
    /// </summary>
    public static void ApplyCursorImmediate(bool hidden, nint hwnd)
    {
        if (hwnd == 0 || GetForegroundWindow() != hwnd) return;
        if (!IsCursorInsideWindow(hwnd)) return;

        if (hidden)
        {
            // Passing NULL to Win32 SetCursor immediately removes the hardware cursor sprite
            // even while the mouse is completely stationary (no WM_MOUSEMOVE needed).
            SetCursor(0);
        }
        else
        {
            nint arrow = LoadCursorW(0, IdcArrow);
            if (arrow != 0)
                SetCursor(arrow);
        }
    }

    /// <summary>
    /// Returns a cached 100% transparent InputCursor, or null if creation failed.
    /// Must be called on the WinUI UI thread.
    /// </summary>
    public static InputCursor? GetHiddenCursor()
    {
        if (_initAttempted)
            return _hiddenCursor;

        _initAttempted = true;
        try
        {
            int width = GetSystemMetrics(SmCxCursor);
            int height = GetSystemMetrics(SmCyCursor);
            if (width <= 0) width = 32;
            if (height <= 0) height = 32;

            int stride = ((width + 15) / 16) * 2;
            int byteCount = stride * height;
            byte[] andPlane = new byte[byteCount];
            byte[] xorPlane = new byte[byteCount];
            Array.Fill(andPlane, (byte)0xFF); // AND=1, XOR=0 -> transparent pixel

            nint hInst = GetModuleHandleW(0);
            nint hCursor;
            fixed (byte* pAnd = andPlane)
            fixed (byte* pXor = xorPlane)
            {
                hCursor = CreateCursor(hInst, 0, 0, width, height, pAnd, pXor);
            }

            if (hCursor == 0)
            {
                AppLog.Warn("CursorInterop", "CreateCursor returned 0");
                return null;
            }

            using IObjectReference factory = ActivationFactory.Get("Microsoft.UI.Input.InputCursor");
            Guid iid = IID_IInputCursorStaticsInterop;
            int qiHr = Marshal.QueryInterface(factory.ThisPtr, in iid, out nint interopPtr);
            if (qiHr < 0 || interopPtr == 0)
            {
                AppLog.Warn("CursorInterop", $"QueryInterface IInputCursorStaticsInterop failed hr=0x{qiHr:X8}");
                DestroyCursor(hCursor);
                return null;
            }

            try
            {
                // IInputCursorStaticsInterop inherits IInspectable (6 methods), so CreateFromHCursor is vtable slot 6.
                void** vtbl = *(void***)interopPtr;
                var createFromHCursor = (delegate* unmanaged[MemberFunction]<nint, nint, nint*, int>)vtbl[6];
                nint cursorAbi = 0;
                int hr = createFromHCursor(interopPtr, hCursor, &cursorAbi);
                if (hr < 0 || cursorAbi == 0)
                {
                    AppLog.Warn("CursorInterop", $"CreateFromHCursor failed hr=0x{hr:X8}");
                    DestroyCursor(hCursor);
                    return null;
                }

                try
                {
                    _hiddenCursor = InputCursor.FromAbi(cursorAbi);
                    _hiddenHCursor = hCursor;
                    AppLog.Info("CursorInterop", $"Created transparent InputCursor ({width}x{height})");
                    return _hiddenCursor;
                }
                finally
                {
                    Marshal.Release(cursorAbi);
                }
            }
            finally
            {
                Marshal.Release(interopPtr);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("CursorInterop", "Failed to create transparent InputCursor", ex);
            return null;
        }
    }
}
