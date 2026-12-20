namespace RankOverlay.Windows;

internal sealed class CaptureWindowDialog : Form
{
    private readonly ListBox _windows = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true, Sorted = true
    };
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
        ClientSize = new Size(600, 360);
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

    private void RefreshWindows()
    {
        var windows = CaptureWindow.Enumerate();
        var previous = Selection;
        _windows.BeginUpdate();
        try
        {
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
}
