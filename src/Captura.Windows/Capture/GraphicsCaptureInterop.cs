using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using SharpDX.Direct3D11;

namespace Captura.Video
{
    // Win32 窗口、SharpDX 和 Windows.Graphics.Capture 之间的接口转换。
    static class GraphicsCaptureInterop
    {
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IGraphicsCaptureItemInterop
        {
            IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        }

        [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDirect3DDxgiInterfaceAccess
        {
            IntPtr GetInterface(ref Guid iid);
        }

        [DllImport("d3d11.dll", PreserveSig = false)]
        static extern IntPtr CreateDirect3D11DeviceFromDXGIDevice(IntPtr device);

        static T Wrap<T>(IntPtr pointer)
        {
            try
            {
                return (T)Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }

        public static GraphicsCaptureItem CreateItem(IntPtr window)
        {
            var factory = (IGraphicsCaptureItemInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
            var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            return Wrap<GraphicsCaptureItem>(factory.CreateForWindow(window, ref iid));
        }

        public static IDirect3DDevice CreateDevice(Device device)
        {
            using var multithread = device.ImmediateContext.QueryInterface<Multithread>();
            multithread.SetMultithreadProtected(true);

            using var dxgi = device.QueryInterface<SharpDX.DXGI.Device>();
            return Wrap<IDirect3DDevice>(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer));
        }

        public static Texture2D OpenTexture(IDirect3DSurface surface)
        {
            var iid = typeof(Texture2D).GUID;
            var access = (IDirect3DDxgiInterfaceAccess)surface;
            // SharpDX 接管 GetInterface 返回的引用，调用方负责释放 Texture2D。
            return new Texture2D(access.GetInterface(ref iid));
        }
    }
}
