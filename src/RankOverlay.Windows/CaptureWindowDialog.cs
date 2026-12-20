namespace RankOverlay.Windows;

internal sealed class CaptureWindowDialog : Form
{
    private readonly ThumbnailList _windows = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 88, Sorted = true
    };
    private readonly Dictionary<int, WindowThumbnail> _thumbnails = [];
    private bool _resizing;
    private bool _thumbnailUpdateQueued;
    private readonly Label _hint = new() { AutoSize = true };
    private readonly Button _select = new()
    {
        Text = "選択", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false
    };

    internal CaptureWindowDialog()
    {
        Text = "キャプチャ対象のウィンドウを選択";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        ClientSize = new Size(650, 440);
        MinimumSize = new Size(540, 230);

        var refresh = new Button { Text = "一覧を更新", AutoSize = true };
        var system = new Button { Text = "Windows 標準の選択…", AutoSize = true, DialogResult = DialogResult.Retry };
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        footer.Controls.AddRange([_select, cancel, refresh, system]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_hint, 0, 0);
        layout.Controls.Add(_windows, 0, 1);
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);

        AcceptButton = _select;
        CancelButton = cancel;
        _windows.SelectedIndexChanged += (_, _) => _select.Enabled = Selection is not null;
        _windows.DrawItem += DrawWindow;
        _windows.ViewportScrolled += QueueThumbnailUpdate;
        _windows.MouseDoubleClick += (_, args) =>
        {
            int index = _windows.IndexFromPoint(args.Location);
            if (args.Button != MouseButtons.Left || index < 0 || !_windows.GetItemRectangle(index).Contains(args.Location)) return;
            _windows.SelectedIndex = index;
            DialogResult = DialogResult.OK;
        };
        refresh.Click += (_, _) => RefreshWindows();
        RefreshWindows();
    }

    internal CaptureWindow? Selection => _windows.SelectedItem as CaptureWindow;

    private Rectangle PreviewBounds(Rectangle row)
    {
        int inset = LogicalToDeviceUnits(6);
        return new Rectangle(row.X + inset, row.Y + inset, LogicalToDeviceUnits(136), row.Height - 2 * inset);
    }

    private void DrawWindow(object? sender, DrawItemEventArgs args)
    {
        // Native scrolling can redraw rows directly without dispatching WM_PAINT.
        QueueThumbnailUpdate();
        args.DrawBackground();
        if (args.Index < 0) return;
        var preview = PreviewBounds(args.Bounds);
        args.Graphics.FillRectangle(SystemBrushes.ControlDark, preview);
        int left = preview.Right + LogicalToDeviceUnits(10);
        var title = new Rectangle(left, args.Bounds.Top, Math.Max(0, args.Bounds.Right - left), args.Bounds.Height);
        TextRenderer.DrawText(args.Graphics, ((CaptureWindow)_windows.Items[args.Index]).Title, _windows.Font, title,
            args.ForeColor, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix);
        args.DrawFocusRectangle();
    }

    private bool CanUpdateThumbnails => !_resizing && Visible && IsHandleCreated && _windows.IsHandleCreated;

    private void QueueThumbnailUpdate()
    {
        if (_thumbnailUpdateQueued || !CanUpdateThumbnails) return;
        // Native paints can occur inside layout. Read row bounds only after the message returns.
        _thumbnailUpdateQueued = true;
        BeginInvoke(() =>
        {
            _thumbnailUpdateQueued = false;
            if (CanUpdateThumbnails) UpdateThumbnails();
        });
    }

    private void UpdateThumbnails()
    {
        var listBounds = _windows.ClientRectangle;
        var origin = PointToClient(_windows.PointToScreen(Point.Empty));
        int first = Math.Max(0, _windows.TopIndex);
        int next = first;
        for (; next < _windows.Items.Count; next++)
        {
            var bounds = PreviewBounds(_windows.GetItemRectangle(next));
            if (bounds.Width <= 0 || bounds.Height <= 0 || !listBounds.Contains(bounds)) break;
            bounds.Offset(origin);
            if (!_thumbnails.TryGetValue(next, out var thumbnail))
            {
                var window = (CaptureWindow)_windows.Items[next];
                _thumbnails.Add(next, thumbnail = new WindowThumbnail(Handle, window.Handle));
            }
            thumbnail.ShowIn(bounds);
        }

        // Dictionary removal does not invalidate its enumerator on .NET.
        foreach (var (index, thumbnail) in _thumbnails)
        {
            if (index >= first && index < next) continue;
            thumbnail.Dispose();
            _thumbnails.Remove(index);
        }
    }

    private void ClearThumbnails()
    {
        foreach (var thumbnail in _thumbnails.Values) thumbnail.Dispose();
        _thumbnails.Clear();
    }

    protected override void OnResizeBegin(EventArgs e)
    {
        _resizing = true;
        ClearThumbnails();
        base.OnResizeBegin(e);
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        _resizing = false;
        QueueThumbnailUpdate();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _thumbnailUpdateQueued = false;
        ClearThumbnails();
        base.OnHandleDestroyed(e);
    }

    private void RefreshWindows()
    {
        var windows = CaptureWindow.Enumerate();
        var previous = Selection;
        _windows.BeginUpdate();
        try
        {
            ClearThumbnails();
            _windows.Items.Clear();
            foreach (var window in windows) _windows.Items.Add(window);
            _windows.SelectedItem = previous;
        }
        finally { _windows.EndUpdate(); }
        _hint.Text = windows.Count == 0
            ? "ウィンドウが見つかりません。一覧を更新するか、Windows 標準の選択を開いてください。"
            : "雀魂のウィンドウをダブルクリックするか、選んで Enter キーを押してください。";
        ActiveControl = _windows;
    }

    private sealed class ThumbnailList : ListBox
    {
        internal event Action? ViewportScrolled;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ScaleRows();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            ScaleRows();
        }

        private void ScaleRows() => ItemHeight = Math.Min(255, LogicalToDeviceUnits(88));

        protected override void WndProc(ref Message message)
        {
            const int WmKeyDown = 0x0100;
            const int WmVerticalScroll = 0x0115;
            const int WmMouseWheel = 0x020A;
            base.WndProc(ref message);
            if (message.Msg is WmVerticalScroll or WmMouseWheel or WmKeyDown)
                ViewportScrolled?.Invoke();
        }
    }
}
