using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;

namespace RankOverlay;

public readonly struct FrameGeometry
{
    // The reference screenshots include a title bar and two black rows below the game.
    // The saved rectangles keep their reference coordinates, not the coordinates of a live window.
    internal static readonly Rectangle ReferenceViewport = new(0, 45, 2563, 1439);
    private static readonly Rectangle ReferenceWindow = new(0, 0, 2563, 1486);
    internal static readonly FrameGeometry Template = new(ReferenceWindow.Size, ReferenceWindow, ReferenceWindow);
    private const int Samples = 16;

    private FrameGeometry(Size frameSize, Rectangle viewport, Rectangle reference)
    {
        FrameSize = frameSize;
        Viewport = viewport;
        Reference = reference;
    }

    public Size FrameSize { get; }
    internal Rectangle Viewport { get; }
    internal Rectangle Reference { get; }

    public RectangleF ToFrame(Rectangle region)
    {
        var xScale = Viewport.Width / (float)Reference.Width;
        var yScale = Viewport.Height / (float)Reference.Height;
        return new(Viewport.X + (region.X - Reference.X) * xScale,
            Viewport.Y + (region.Y - Reference.Y) * yScale,
            region.Width * xScale, region.Height * yScale);
    }

    internal FrameGeometry OffsetBy(Point offset) =>
        new(FrameSize, Viewport, new(Reference.X - offset.X, Reference.Y - offset.Y, Reference.Width, Reference.Height));

    internal FrameGeometry? CenterAtWidthScale()
    {
        // In taller windows the result panel scales with width and stays vertically centered.
        int height = (int)Math.Round(Viewport.Height * (double)Reference.Width / Viewport.Width);
        return height > Reference.Height + 2
            ? new(FrameSize, Viewport, new(Reference.X, Reference.Y - (height - Reference.Height) / 2, Reference.Width, height))
            : null;
    }

    internal FrameGeometry CenterAtHeightScale()
    {
        int width = (int)Math.Round(Viewport.Width * (double)Reference.Height / Viewport.Height);
        return new(FrameSize, Viewport, new(Reference.X + (Reference.Width - width) / 2, Reference.Y, width, Reference.Height));
    }

    public static FrameGeometry Detect(Image<Rgb24> frame)
    {
        int top = 0, bottom = frame.Height;
        // WGC may include a thin border in a different color above the title bar.
        var limit = frame.Height / 8;
        while (top < limit && IsTitleBarRow(frame, top)) top++;
        // Do not mistake an entire uniform scene for window chrome.
        if (top == limit) top = 0;

        while (top < bottom && IsBlackRow(frame, top)) top++;
        while (bottom > top && IsBlackRow(frame, bottom - 1)) bottom--;
        if (bottom == top) return new(frame.Size, frame.Bounds, ReferenceViewport);

        // If the entire reference window was scaled, use its exact transform. Resampling can
        // blend chrome and game pixels at the boundary, so an edge scan alone can be off by a pixel.
        var windowScale = frame.Height / (double)ReferenceWindow.Height;
        const int edgeTolerance = 3;
        if (top > 0 &&
            Math.Abs(frame.Width - ReferenceWindow.Width * windowScale) <= edgeTolerance &&
            Math.Abs(top - ReferenceViewport.Top * windowScale) <= edgeTolerance &&
            Math.Abs(bottom - ReferenceViewport.Bottom * windowScale) <= edgeTolerance)
            return new(frame.Size, frame.Bounds, ReferenceWindow);

        var height = bottom - top;
        int width = (int)Math.Round(height * (double)ReferenceViewport.Width / ReferenceViewport.Height);
        int left = (frame.Width - width) / 2;
        if (left > 2 && IsBlackColumn(frame, left / 2, top, height) &&
            IsBlackColumn(frame, frame.Width - 1 - left / 2, top, height))
            return new(frame.Size, new(left, top, width, height), ReferenceViewport);

        // Without visible side bars, use the available width (including small rounding differences).
        return new(frame.Size, new(0, top, frame.Width, height), ReferenceViewport);
    }

    private static bool IsTitleBarRow(Image<Rgb24> frame, int y)
    {
        var row = frame.DangerousGetPixelRowMemory(y).Span;
        var color = row[row.Length / 2];
        // Neutral dark chrome is distinct from colored padding; black is trimmed separately.
        if (IsBlack(color) || (color.R < 96 && (Math.Abs(color.R - color.G) > 8 || Math.Abs(color.R - color.B) > 8)))
            return false;
        const int tolerance = 12;
        int mismatches = 0;
        for (int i = 1; i < Samples; i++)
        {
            var pixel = row[i * row.Length / Samples];
            if ((Math.Abs(pixel.R - color.R) > tolerance || Math.Abs(pixel.G - color.G) > tolerance ||
                 Math.Abs(pixel.B - color.B) > tolerance) && ++mismatches > 2)
                return false;
        }
        return true;
    }

    private static bool IsBlackRow(Image<Rgb24> frame, int y)
    {
        var row = frame.DangerousGetPixelRowMemory(y).Span;
        for (int i = 1; i < Samples; i++)
            if (!IsBlack(row[i * row.Length / Samples])) return false;
        return true;
    }

    private static bool IsBlackColumn(Image<Rgb24> frame, int x, int top, int height)
    {
        for (int i = 1; i < Samples; i++)
            if (!IsBlack(frame.DangerousGetPixelRowMemory(top + i * height / Samples).Span[x])) return false;
        return true;
    }

    private static bool IsBlack(Rgb24 pixel) => pixel.R <= 4 && pixel.G <= 4 && pixel.B <= 4;
}
