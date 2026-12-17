using System.Runtime.InteropServices;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Foundation.Metadata;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace MabiTool.Recording;

/// <summary>Windows Graphics Capture를 Win32 창과 Vortice D3D11에 잇는 interop.</summary>
internal static unsafe partial class CaptureInterop
{
    private static readonly Guid CaptureItemInteropId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid CaptureItemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid DxgiInterfaceAccessId = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    public static GraphicsCaptureItem CreateItem(IntPtr window)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out var name));
        IntPtr factory = 0, item = 0;
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, CaptureItemInteropId, out factory));
            // IGraphicsCaptureItemInterop::CreateForWindow
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(void***)factory)[3];
            var id = CaptureItemId;
            Marshal.ThrowExceptionForHR(create(factory, window, &id, &item));
            return GraphicsCaptureItem.FromAbi(item);
        }
        finally
        {
            if (item != 0) Marshal.Release(item);
            if (factory != 0) Marshal.Release(factory);
            WindowsDeleteString(name);
        }
    }

    public static IDirect3DDevice CreateWinRtDevice(ID3D11Device device)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var pointer));
        try { return MarshalInterface<IDirect3DDevice>.FromAbi(pointer); }
        finally { Marshal.Release(pointer); }
    }

    public static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var unknown = ((IWinRTObject)surface).NativeObject.ThisPtr;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, DxgiInterfaceAccessId, out var access));
        try
        {
            // IDirect3DDxgiInterfaceAccess::GetInterface
            var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)access)[3];
            var id = typeof(ID3D11Texture2D).GUID;
            IntPtr texture;
            Marshal.ThrowExceptionForHR(getInterface(access, &id, &texture));
            return new ID3D11Texture2D(texture);
        }
        finally { Marshal.Release(access); }
    }

    /// <summary>캡처 중 표시되는 노란 테두리를 끈다. 지원하지 않으면 그대로 둔다.</summary>
    public static void TryHideBorder(GraphicsCaptureSession session)
    {
        if (!ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired")) return;
        try
        {
            GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless).AsTask().Wait(2000);
            session.IsBorderRequired = false;
        }
        catch (Exception e) { Core.Log.Warn($"캡처 테두리를 숨기지 못했습니다: {e.Message}"); }
    }

    /// <summary>캡처 이미지 안에서 제목 표시줄과 테두리를 뺀 클라이언트 영역. 최소화 상태면 null.</summary>
    public static RawRect? GetClientArea(IntPtr window)
    {
        if (IsIconic(window) || !GetClientRect(window, out var client) || client.Right < 64 || client.Bottom < 64) return null;
        if (DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var frame, sizeof(Rect)) != 0) return null;
        var origin = new Point();
        if (!ClientToScreen(window, ref origin)) return null;

        var left = Math.Max(0, origin.X - frame.Left);
        var top = Math.Max(0, origin.Y - frame.Top);
        // NV12와 하드웨어 인코더는 짝수 크기를 요구한다.
        return new RawRect(left, top, left + (client.Right & ~1), top + (client.Bottom & ~1));
    }

    public static bool WindowExists(IntPtr window) => IsWindow(window);

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }

    [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(IntPtr classId, in Guid iid, out IntPtr factory);
    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int WindowsCreateString(string source, int length, out IntPtr value);
    [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(IntPtr value);
    [LibraryImport("d3d11.dll")] private static partial int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr device);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(IntPtr window, out Rect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(IntPtr window, ref Point point);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(IntPtr window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindow(IntPtr window);
}
