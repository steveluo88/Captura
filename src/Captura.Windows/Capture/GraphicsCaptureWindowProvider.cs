using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Captura.Native;
using Captura.Windows.DirectX;
using SharpDX.Direct2D1;
using SharpDX.Direct3D11;
using SharpDX.Mathematics.Interop;
using D2DBitmap = SharpDX.Direct2D1.Bitmap;

namespace Captura.Video
{
    sealed class GraphicsCaptureWindowProvider : IImageProvider
    {
        const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
        const int BufferCount = 2;

        readonly IWindow _window;
        readonly GraphicsCaptureItem _item;
        readonly Direct2DEditorSession _editor;
        readonly IDirect3DDevice _device;
        readonly bool _includeCursor;
        readonly Stopwatch _pendingResize = new Stopwatch();

        Direct3D11CaptureFramePool _pool;
        GraphicsCaptureSession _session;
        SizeInt32 _poolSize;
        Texture2D _snapshot;
        D2DBitmap _bitmap;
        RawRectangleF _destination;
        volatile bool _closed;

        public int Width { get; }
        public int Height { get; }
        public Func<Point, Point> PointTransform { get; }
        public IBitmapFrame DummyFrame => Texture2DFrame.DummyFrame;

        public GraphicsCaptureWindowProvider(IWindow window, IPreviewWindow preview, bool includeCursor)
        {
            _window = window;
            _includeCursor = includeCursor;
            if (!window.IsAlive)
                throw new WindowClosedException();
            if (User32.IsIconic(window.Handle))
                throw new InvalidOperationException("Restore the window before starting background capture.");
            if (!GraphicsCaptureSession.IsSupported())
                throw new NotSupportedException("Windows Graphics Capture is unavailable. Turn off background capture to use traditional mode.");

            try
            {
                _item = GraphicsCaptureInterop.CreateItem(window.Handle);
                _item.Closed += OnClosed;
                _poolSize = _item.Size;
                Width = _poolSize.Width & ~1;
                Height = _poolSize.Height & ~1;
                if (Width <= 0 || Height <= 0)
                    throw new InvalidOperationException("The selected window has no visible content.");

                PointTransform = WindowProvider.GetTransformer(window, new Size(Width, Height));
                _editor = new Direct2DEditorSession(Width, Height, preview);
                _device = GraphicsCaptureInterop.CreateDevice(_editor.Device);
                StartSession();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        void OnClosed(GraphicsCaptureItem sender, object args) => _closed = true;

        void StartSession()
        {
            _session?.Dispose();
            _pool?.Dispose();
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, Format, BufferCount, _poolSize);
            _session = _pool.CreateCaptureSession(_item);

            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
                _session.IsCursorCaptureEnabled = _includeCursor;
            else if (!_includeCursor)
                throw new NotSupportedException("Hiding the cursor in background capture requires Windows 10 version 2004 or later.");

            _session.StartCapture();
        }

        public IEditableFrame Capture()
        {
            // 首帧有界等待。静止窗口不一定产生新帧，使用未叠加标注的画面刷新计时器等覆盖层。
            var start = Stopwatch.GetTimestamp();
            while (true)
            {
                if (_closed || !_window.IsAlive)
                    throw new WindowClosedException();

                if (!User32.IsIconic(_window.Handle))
                {
                    UpdateSnapshot();

                    // 静态窗口在缩放时可能只重画一次。新帧池若未收到画面，
                    // 为同一窗口重启一次会话以请求首帧，不打扰正在连续缩放的窗口。
                    if (_pendingResize.ElapsedMilliseconds >= 150)
                    {
                        _pendingResize.Reset();
                        StartSession();
                    }
                }

                if (_snapshot != null)
                    break;
                if (Stopwatch.GetTimestamp() - start >= 3 * Stopwatch.Frequency)
                    throw new TimeoutException("No window frames received. Check that the window is running and not minimized.");

                Thread.Sleep(10);
            }

            var frame = new Direct2DEditor(_editor);
            _editor.RenderTarget.Clear(new RawColor4(0, 0, 0, 1));
            _editor.RenderTarget.DrawBitmap(_bitmap, _destination, 1, BitmapInterpolationMode.Linear);
            return frame;
        }

        void UpdateSnapshot()
        {
            // 只复制双缓冲池中最新的一帧，避免暂停恢复后重复处理旧画面。
            SizeInt32 size;
            using (var first = _pool.TryGetNextFrame())
            {
                if (first == null)
                    return;

                using var second = _pool.TryGetNextFrame();
                var frame = second ?? first;
                size = frame.ContentSize;
                if (size.Width <= 0 || size.Height <= 0)
                    return;

                if (size.Width == _poolSize.Width && size.Height == _poolSize.Height)
                {
                    // 缩放时新内容尺寸可能配着旧纹理。CopyResource 要求两端尺寸一致。
                    using var texture = GraphicsCaptureInterop.OpenTexture(frame.Surface);
                    var actual = texture.Description;
                    if (actual.Width == size.Width && actual.Height == size.Height)
                    {
                        CopySnapshot(texture, size);
                        _pendingResize.Reset();
                    }
                    return;
                }
            }

            // 释放旧帧后再调整帧池。编码尺寸不变，等到新画面可用时再替换快照。
            _pool.Recreate(_device, Format, BufferCount, size);
            _poolSize = size;
            _pendingResize.Restart();
        }

        void CopySnapshot(Texture2D source, SizeInt32 size)
        {
            if (_snapshot == null || _snapshot.Description.Width != size.Width || _snapshot.Description.Height != size.Height)
            {
                _bitmap?.Dispose();
                _snapshot?.Dispose();

                var desc = _editor.DesktopTexture.Description;
                desc.Width = size.Width;
                desc.Height = size.Height;
                _snapshot = new Texture2D(_editor.Device, desc);
                using var surface = _snapshot.QueryInterface<SharpDX.DXGI.Surface>();
                _bitmap = new D2DBitmap(_editor.RenderTarget, surface,
                    new BitmapProperties(new PixelFormat(desc.Format, AlphaMode.Ignore)));

                var scale = Math.Min((float)Width / size.Width, (float)Height / size.Height);
                _destination = new RawRectangleF(0, 0, size.Width * scale, size.Height * scale);
            }

            _editor.Device.ImmediateContext.CopyResource(source, _snapshot);
        }

        public void Dispose()
        {
            if (_item != null)
                _item.Closed -= OnClosed;
            _session?.Dispose();
            _pool?.Dispose();
            _bitmap?.Dispose();
            _snapshot?.Dispose();
            _device?.Dispose();
            _editor?.Dispose();
        }
    }
}
