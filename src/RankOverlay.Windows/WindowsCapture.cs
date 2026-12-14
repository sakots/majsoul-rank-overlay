using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using RgbImage = SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgb24>;

namespace RankOverlay.Windows;

internal sealed class WindowsCapture : IDisposable
{
    private const int BufferCount = 3;
    private const DirectXPixelFormat PixelFormat = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private static readonly Guid DxgiAccessId = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid TextureId = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private readonly GraphicsCaptureItem _item;
    private readonly object _gate = new();
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDirect3DDevice? _winRtDevice;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private ID3D11Texture2D? _staging;
    private RgbImage? _pixels;
    private SizeInt32 _size;

    // One queued frame, one frame being sampled and a buffer for WGC to fill.
    private Direct3D11CaptureFrame? _latest;
    private long _latestArrival;
    private Exception? _arrivalError;
    private bool _resizing;
    private bool _closed;

    internal WindowsCapture(GraphicsCaptureItem item)
    {
        _item = item;
        Name = item.DisplayName;
        _size = item.Size;
        if (_size.Width <= 0 || _size.Height <= 0)
            throw new InvalidOperationException("選択したウィンドウに表示できる領域がありません。");

        try
        {
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
            _device = device;
            _context = context;
            using (var multithread = context.QueryInterface<ID3D11Multithread>())
                multithread.SetMultithreadProtected(true);
            using var dxgi = device.QueryInterface<IDXGIDevice>();
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var nativeDevice));
            try { _winRtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(nativeDevice); }
            finally { Marshal.Release(nativeDevice); }

            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winRtDevice, PixelFormat, BufferCount, _size);
            _session = _pool.CreateCaptureSession(item);
            _session.IsCursorCaptureEnabled = false;
            _item.Closed += OnClosed;
            _pool.FrameArrived += OnFrameArrived;
            _session.StartCapture();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal string Name { get; }

    internal bool IsClosed
    {
        get { lock (_gate) return _closed; }
    }

    private void OnClosed(GraphicsCaptureItem sender, object args)
    {
        lock (_gate)
        {
            _closed = true;
            ClearLatest();
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        lock (_gate)
        {
            if (!_closed && !_resizing && _arrivalError is null)
                DrainFrames(sender);
        }
    }

    private void DrainFrames(Direct3D11CaptureFramePool pool)
    {
        try
        {
            for (var i = 0; i < BufferCount; i++)
            {
                var frame = pool.TryGetNextFrame();
                if (frame is null) break;
                _latest?.Dispose();
                _latest = frame;
                _latestArrival = Stopwatch.GetTimestamp();
            }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            _arrivalError = error;
        }
    }

    // Called serially with Dispose and with recognition of the previous sample.
    // The returned image is borrowed until the next sample.
    internal RgbImage? ReadLatest(bool includePreview, out Bitmap? preview)
    {
        preview = null;
        Direct3D11CaptureFrame? frame;
        long arrival;
        lock (_gate)
        {
            if (_closed) return null;
            if (_arrivalError is not null)
                throw new InvalidOperationException("フレームを取得できませんでした。", _arrivalError);
            frame = _latest;
            arrival = _latestArrival;
            _latest = null;
        }
        if (frame is null) return null;

        SizeInt32 size;
        using (frame)
        {
            if (Stopwatch.GetElapsedTime(arrival) > TimeSpan.FromSeconds(2)) return null;
            size = frame.ContentSize;
            if (size.Width <= 0 || size.Height <= 0) return null;
            if (size.Width == _size.Width && size.Height == _size.Height)
                return ReadPixels(frame.Surface, size.Width, size.Height, includePreview, out preview);
        }

        // The texture is still sized for the old window. Do not sample clipped or padded pixels.
        Resize(size);
        return null;
    }

    // The form serializes export with sampling and disposal. Save the sampled pixels, not the preview.
    internal void SaveLastSample(string path)
    {
        var pixels = _pixels ?? throw new InvalidOperationException("まだ画像が取得できていません。プレビューが表示されてから保存してください。");
        using var output = File.Create(path);
        pixels.Save(output, new PngEncoder());
    }

    private void Resize(SizeInt32 size)
    {
        lock (_gate)
        {
            if (_closed) return;
            _resizing = true;
            ClearLatest();
        }

        _pool!.Recreate(_winRtDevice, PixelFormat, BufferCount, size);
        _size = size;
        _staging?.Dispose();
        _staging = null;
        _pixels?.Dispose();
        _pixels = null;

        lock (_gate)
        {
            _resizing = false;
            if (!_closed) DrainFrames(_pool);
        }
    }

    private unsafe RgbImage? ReadPixels(IDirect3DSurface surface, int width, int height, bool includePreview, out Bitmap? preview)
    {
        preview = null;
        using var source = GetTexture(surface);
        if (_staging is null)
        {
            var description = source.Description;
            description.BindFlags = BindFlags.None;
            description.CPUAccessFlags = CpuAccessFlags.Read;
            description.Usage = ResourceUsage.Staging;
            description.MiscFlags = ResourceOptionFlags.None;
            _staging = _device!.CreateTexture2D(description);
        }
        var context = _context!;
        context.CopyResource(_staging, source);
        var mapped = context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var data = (byte*)mapped.DataPointer;
            var stride = (int)mapped.RowPitch;
            if (IsBlank(data, stride, width, height)) return null;

            var pixels = _pixels ??= new RgbImage(width, height);
            pixels.ProcessPixelRows(rows =>
            {
                for (var y = 0; y < height; y++)
                {
                    var src = data + y * stride;
                    var dest = rows.GetRowSpan(y);
                    for (var x = 0; x < dest.Length; x++, src += 4)
                        dest[x] = new Rgb24(src[2], src[1], src[0]);
                }
            });
            if (includePreview) preview = CreatePreview(data, stride, width, height);
            return pixels;
        }
        finally
        {
            context.Unmap(_staging, 0);
        }
    }

    private static unsafe bool IsBlank(byte* data, int stride, int width, int height)
    {
        // A suspended capture can yield a black frame. It is not evidence that the result screen closed.
        for (var y = 1; y < 8; y++)
        {
            var row = (uint*)(data + (height * y / 8) * stride);
            for (var x = 1; x < 8; x++)
                if ((row[width * x / 8] & 0x00FFFFFF) != 0) return false;
        }
        return true;
    }

    private static unsafe Bitmap CreatePreview(byte* data, int stride, int width, int height)
    {
        var ratio = Math.Min(1, Math.Min(1000d / width, 640d / height));
        var previewWidth = Math.Max(1, (int)Math.Round(width * ratio));
        var previewHeight = Math.Max(1, (int)Math.Round(height * ratio));
        const System.Drawing.Imaging.PixelFormat format = System.Drawing.Imaging.PixelFormat.Format32bppRgb;
        var bitmap = new Bitmap(previewWidth, previewHeight, format);
        try
        {
            var bounds = new Rectangle(0, 0, previewWidth, previewHeight);
            var locked = bitmap.LockBits(bounds, ImageLockMode.WriteOnly, format);
            try
            {
                for (var y = 0; y < previewHeight; y++)
                {
                    var src = (uint*)(data + (y * height / previewHeight) * stride);
                    var dest = (uint*)((byte*)locked.Scan0 + y * locked.Stride);
                    for (var x = 0; x < previewWidth; x++)
                        dest[x] = src[x * width / previewWidth];
                }
            }
            finally { bitmap.UnlockBits(locked); }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private void ClearLatest()
    {
        _latest?.Dispose();
        _latest = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            ClearLatest();
        }
        _item.Closed -= OnClosed;
        if (_pool is not null) _pool.FrameArrived -= OnFrameArrived;
        _session?.Dispose();
        _pool?.Dispose();
        _pixels?.Dispose();
        _staging?.Dispose();
        _winRtDevice?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }

    private static unsafe ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var surfacePointer = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            var accessId = DxgiAccessId;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfacePointer, in accessId, out var access));
            try
            {
                // IDirect3DDxgiInterfaceAccess::GetInterface is the first method after IUnknown.
                var getInterface = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)access)[3];
                var textureId = TextureId;
                nint texture;
                Marshal.ThrowExceptionForHR(getInterface(access, &textureId, &texture));
                return new ID3D11Texture2D(texture);
            }
            finally { Marshal.Release(access); }
        }
        finally { MarshalInterface<IDirect3DSurface>.DisposeAbi(surfacePointer); }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
}
