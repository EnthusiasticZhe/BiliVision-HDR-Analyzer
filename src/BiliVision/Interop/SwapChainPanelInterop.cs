using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;

namespace BiliVision.Interop;

/// <summary>
/// Binds a DXGI composition swapchain (owned by mpv) to a WinUI 3 SwapChainPanel.
/// </summary>
internal static unsafe class SwapChainPanelInterop
{
    // WinUI 3 ISwapChainPanelNative from microsoft.ui.xaml.media.dxinterop.h
    private static readonly Guid IID_ISwapChainPanelNative = new("63aad0b8-7c24-40ff-85a8-640d944cc325");

    public static void SetSwapChain(SwapChainPanel panel, nint swapChain)
    {
        try
        {
            nint unknown = ((WinRT.IWinRTObject)panel).NativeObject.ThisPtr;
            if (unknown == 0)
            {
                AppLog.Warn("SwapChainPanelInterop", "NativeObject.ThisPtr is 0");
                return;
            }
            Guid iid = IID_ISwapChainPanelNative;
            int hr = Marshal.QueryInterface(unknown, in iid, out nint native);
            if (hr < 0 || native == 0)
            {
                AppLog.Error("SwapChainPanelInterop", $"QueryInterface ISwapChainPanelNative failed hr=0x{hr:X8}");
                return;
            }
            try
            {
                var vtbl = *(void***)native;
                var setSwapChain = (delegate* unmanaged[MemberFunction]<nint, nint, int>)vtbl[3];
                int setHr = setSwapChain(native, swapChain);
                if (setHr < 0)
                    AppLog.Error("SwapChainPanelInterop", $"SetSwapChain(0x{swapChain:X}) failed hr=0x{setHr:X8}");
                else
                    AppLog.Info("SwapChainPanelInterop", $"SetSwapChain(0x{swapChain:X}) succeeded");
            }
            finally
            {
                Marshal.Release(native);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("SwapChainPanelInterop", $"SetSwapChain(0x{swapChain:X}) threw exception", ex);
        }
    }

    public static void SetTransform(nint swapChain, float m11, float m22, float dx = 0, float dy = 0)
    {
        if (swapChain == 0 || !(m11 > 0) || !(m22 > 0)) return;
        try
        {
            Guid iid = IDXGISwapChain2.IID_Guid;
            int hr = Marshal.QueryInterface(swapChain, in iid, out nint p);
            if (hr < 0 || p == 0) return;
            try
            {
                var sc = (IDXGISwapChain2*)p;
                var m = new DXGI_MATRIX_3X2_F { _11 = m11, _22 = m22, _31 = dx, _32 = dy };
                sc->SetMatrixTransform(&m);
            }
            finally
            {
                Marshal.Release(p);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("SwapChainPanelInterop", "SetTransform failed", ex);
        }
    }

    public static void ClearHdrMetadata(nint swapChain)
    {
        if (swapChain == 0) return;
        try
        {
            Guid iid = IDXGISwapChain4.IID_Guid;
            int hr = Marshal.QueryInterface(swapChain, in iid, out nint p);
            if (hr < 0 || p == 0) return;
            try
            {
                var sc4 = (IDXGISwapChain4*)p;
                sc4->SetHDRMetaData(DXGI_HDR_METADATA_TYPE.DXGI_HDR_METADATA_TYPE_NONE, 0, null);
            }
            finally
            {
                Marshal.Release(p);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("SwapChainPanelInterop", $"ClearHdrMetadata failed: {ex.Message}");
        }
    }
}
