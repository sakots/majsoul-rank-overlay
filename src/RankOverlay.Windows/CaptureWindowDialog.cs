namespace RankOverlay.Windows;

internal sealed class CaptureWindowDialog : Form
{
    private readonly CaptureWindowGrid _windows = new() { Dock = DockStyle.Fill };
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
        ClientSize = new Size(720, 440);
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
        _windows.ViewportChanged += QueueThumbnailUpdate;
        _windows.ItemActivate += (_, _) =>
        {
            if (Selection is not null) DialogResult = DialogResult.OK;
        };
        refresh.Click += (_, _) => RefreshWindows();
        RefreshWindows();
    }

    internal CaptureWindow? Selection =>
        _windows.SelectedItems.Count == 0 ? null : (CaptureWindow)_windows.SelectedItems[0].Tag!;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        QueueThumbnailUpdate();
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
        if (listBounds.Width <= 0 || listBounds.Height <= 0)
        {
            ClearThumbnails();
            return;
        }

        var origin = PointToClient(_windows.PointToScreen(Point.Empty));
        int inset = LogicalToDeviceUnits(3);
        for (int index = 0, count = _windows.Items.Count; index < count; index++)
        {
            var bounds = _windows.GetItemRect(index, ItemBoundsPortion.Icon);
            bounds.Inflate(-inset, -inset);
            if (bounds.Width <= 0 || bounds.Height <= 0 || !listBounds.Contains(bounds))
            {
                if (_thumbnails.Remove(index, out var hidden)) hidden.Dispose();
                continue;
            }

            bounds.Offset(origin);
            if (!_thumbnails.TryGetValue(index, out var thumbnail))
            {
                var window = (CaptureWindow)_windows.Items[index].Tag!;
                _thumbnails.Add(index, thumbnail = new WindowThumbnail(Handle, window.Handle));
            }
            thumbnail.ShowIn(bounds);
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
        ListViewItem? selected = null;
        _windows.BeginUpdate();
        try
        {
            ClearThumbnails();
            _windows.Items.Clear();
            foreach (var window in windows)
            {
                var item = _windows.Items.Add(new ListViewItem(window.Title, 0)
                {
                    Tag = window, ToolTipText = window.Title
                });
                if (window == previous) selected = item;
            }
        }
        finally { _windows.EndUpdate(); }
        _windows.Reflow();
        if (selected is not null)
        {
            selected.Selected = selected.Focused = true;
            selected.EnsureVisible();
        }
        _hint.Text = windows.Count == 0
            ? "ウィンドウが見つかりません。一覧を更新するか、Windows 標準の選択を開いてください。"
            : "雀魂のウィンドウをダブルクリックするか、選んで Enter キーを押してください。";
        ActiveControl = _windows;
        QueueThumbnailUpdate();
    }
}
