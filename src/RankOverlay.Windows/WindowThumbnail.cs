using System.Runtime.InteropServices;

namespace RankOverlay.Windows;

internal sealed class WindowThumbnail : IDisposable
{
    private const uint DestinationAndVisibility = 0x01 | 0x08;
    private nint _handle;
    private Rectangle _destination;

    internal WindowThumbnail(nint owner, nint source)
    {
        if (DwmRegisterThumbnail(owner, source, out nint handle) >= 0)
            _handle = handle;
    }

    internal void ShowIn(Rectangle bounds)
    {
        if (_handle == 0) return;
        if (DwmQueryThumbnailSourceSize(_handle, out var source) < 0 || source.Width <= 0 || source.Height <= 0)
        {
            Dispose();
            return;
        }

        var scale = Math.Min(bounds.Width / (double)source.Width, bounds.Height / (double)source.Height);
        int width = Math.Clamp((int)Math.Round(source.Width * scale), 1, bounds.Width);
        int height = Math.Clamp((int)Math.Round(source.Height * scale), 1, bounds.Height);
        var destination = new Rectangle(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height);
        if (destination == _destination) return;

        var properties = new ThumbnailProperties
        {
            Flags = DestinationAndVisibility,
            Destination = new(destination.Left, destination.Top, destination.Right, destination.Bottom),
            Visible = 1
        };
        if (DwmUpdateThumbnailProperties(_handle, in properties) >= 0)
            _destination = destination;
        else
            Dispose();
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        DwmUnregisterThumbnail(_handle);
        _handle = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeSize(int Width, int Height);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public NativeRect Destination;
        public NativeRect Source;
        public byte Opacity;
        public int Visible;
        public int SourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out NativeSize size);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmUpdateThumbnailProperties(nint thumbnail, in ThumbnailProperties properties);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmUnregisterThumbnail(nint thumbnail);
}
