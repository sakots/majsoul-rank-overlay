using System.Runtime.InteropServices;

namespace RankOverlay.Windows;

internal sealed class CaptureWindowGrid : ListView
{
    private readonly ImageList _previewSlot = new() { ColorDepth = ColorDepth.Depth32Bit };
    private bool _layoutQueued;

    internal CaptureWindowGrid()
    {
        View = View.LargeIcon;
        AutoArrange = false;
        BorderStyle = BorderStyle.FixedSingle;
        HideSelection = false;
        LabelWrap = false;
        MultiSelect = false;
        ShowItemToolTips = true;
        Sorting = SortOrder.Ascending;
        LargeImageList = _previewSlot;
    }

    internal event Action? ViewportChanged;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyIconLayout();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ApplyIconLayout();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        QueueReflow();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _layoutQueued = false;
        base.OnHandleDestroyed(e);
    }

    private void QueueReflow()
    {
        if (_layoutQueued || !IsHandleCreated) return;
        _layoutQueued = true;
        BeginInvoke(() =>
        {
            _layoutQueued = false;
            Reflow();
        });
    }

    private void ApplyIconLayout()
    {
        int width = Math.Min(256, LogicalToDeviceUnits(176));
        int height = width * 9 / 16;
        var size = new Size(width, height);
        if (_previewSlot.Images.Count == 0 || _previewSlot.ImageSize != size)
        {
            _previewSlot.Images.Clear();
            _previewSlot.ImageSize = size;
            using var image = new Bitmap(width, height);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(SystemColors.ControlDark);
                int iconSize = LogicalToDeviceUnits(24);
                graphics.DrawIcon(SystemIcons.Application, new Rectangle((width - iconSize) / 2, (height - iconSize) / 2, iconSize, iconSize));
            }
            _previewSlot.Images.Add(image);
            // Materialize the native image list before disposing the temporary bitmap.
            _ = _previewSlot.Handle;
        }

        QueueReflow();
    }

    internal void Reflow()
    {
        if (!IsHandleCreated || ClientSize.Width <= 0) return;
        var layout = new ThumbnailGridLayout(ClientSize.Width, _previewSlot.ImageSize, LogicalToDeviceUnits(24), Font.Height);
        const int LvmSetIconSpacing = 0x1035;
        BeginUpdate();
        try
        {
            SendMessageW(Handle, LvmSetIconSpacing, 0, (layout.RowHeight << 16) | layout.ColumnWidth);
            for (int i = 0, count = Items.Count; i < count; i++)
                Items[i].Position = layout.Position(i);
        }
        finally { EndUpdate(); }
        ViewportChanged?.Invoke();
    }

    protected override void WndProc(ref Message message)
    {
        const int WmReflectNotify = 0x204E;
        const int LvnEndScroll = -181;
        // ListView reports the actual viewport change, regardless of the input that scrolled it.
        bool scrolled = message.Msg == WmReflectNotify && message.LParam != 0 &&
            Marshal.ReadInt32(message.LParam, 2 * IntPtr.Size) == LvnEndScroll;
        base.WndProc(ref message);
        if (scrolled) ViewportChanged?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            LargeImageList = null;
            _previewSlot.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint hwnd, int message, nint wParam, nint lParam);
}

internal readonly struct ThumbnailGridLayout
{
    private readonly int _columns;
    private readonly Point _inset;
    internal int ColumnWidth { get; }
    internal int RowHeight { get; }

    internal ThumbnailGridLayout(int availableWidth, Size thumbnail, int gap, int labelHeight)
    {
        _columns = Math.Max(1, availableWidth / (thumbnail.Width + gap));
        ColumnWidth = Math.Max(thumbnail.Width, availableWidth / _columns);
        RowHeight = thumbnail.Height + labelHeight + gap;
        _inset = new((ColumnWidth - thumbnail.Width) / 2, gap / 4);
    }

    internal Point Position(int index) =>
        new(_inset.X + index % _columns * ColumnWidth, _inset.Y + index / _columns * RowHeight);
}
