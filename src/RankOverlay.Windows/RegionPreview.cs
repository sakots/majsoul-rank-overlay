using PointRegion = SixLabors.ImageSharp.Rectangle;

namespace RankOverlay.Windows;

internal sealed class RegionPreview : Control
{
    private Bitmap? _frame;
    private FrameGeometry _geometry;
    private PointRegion _region;

    internal RegionPreview()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(24, 24, 24);
        ForeColor = Color.White;
        AccessibleName = "ポイントの読み取り範囲プレビュー";
    }

    internal void SetRegion(PointRegion region)
    {
        _region = region;
        Invalidate();
    }

    internal void SetFrame(Bitmap? frame, FrameGeometry geometry = default)
    {
        if (frame is null && _frame is null) return;
        _frame?.Dispose();
        _frame = frame;
        _geometry = geometry;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_frame is not { } frame)
        {
            TextRenderer.DrawText(e.Graphics, "キャプチャ映像がここに表示されます", Font, ClientRectangle,
                ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        var scale = Math.Min(ClientSize.Width / (float)frame.Width, ClientSize.Height / (float)frame.Height);
        var w = frame.Width * scale;
        var h = frame.Height * scale;
        var viewport = new RectangleF((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        e.Graphics.DrawImage(frame, viewport);
        var mapped = _geometry.ToFrame(_region);
        var scaleX = w / _geometry.FrameSize.Width;
        var scaleY = h / _geometry.FrameSize.Height;
        var region = RectangleF.Intersect(viewport, new RectangleF(
            viewport.X + mapped.X * scaleX, viewport.Y + mapped.Y * scaleY,
            mapped.Width * scaleX, mapped.Height * scaleY));
        if (region.IsEmpty) return;
        e.Graphics.DrawRectangle(Pens.Black, region.X - 1, region.Y - 1, region.Width + 2, region.Height + 2);
        e.Graphics.DrawRectangle(Pens.Cyan, region.X, region.Y, region.Width, region.Height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _frame?.Dispose();
        base.Dispose(disposing);
    }
}
