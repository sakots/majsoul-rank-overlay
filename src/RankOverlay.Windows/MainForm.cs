using System.Text.Json;
using Windows.Graphics.Capture;
using WinRT.Interop;
using PointRegion = SixLabors.ImageSharp.Rectangle;

namespace RankOverlay.Windows;

internal sealed class MainForm : Form
{
    private readonly DesktopEngine _engine;
    private OverlaySettings _saved;
    private readonly SemaphoreSlim _worker = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly System.Windows.Forms.Timer _sampling = new() { Interval = 900 };
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly ToolStripMenuItem _updateStatus = new() { Enabled = false, Available = false };
    private readonly Form _optionsDialog;
    private readonly Label _optionsStatus = Caption("");
    private readonly Button? _checkUpdates;
    private readonly Button? _installUpdate;
    private readonly Label? _updateCheckStatus;
    private Task<InstalledUpdates.CheckResult>? _updateCheck;
    private readonly RadioButton _autoMode = new() { Text = "自動", AutoSize = true };
    private readonly RadioButton _threePlayer = new() { Text = "三麻", AutoSize = true };
    private readonly RadioButton _fourPlayer = new() { Text = "四麻", AutoSize = true };
    private readonly NotifyIcon _tray;
    private readonly Icon _appIcon = new(typeof(MainForm), "Assets.App.ico");
    private readonly RegionPreview _preview = new() { Dock = DockStyle.Fill };
    private readonly TextBox _threePlayerOutput = new() { Dock = DockStyle.Fill };
    private readonly TextBox _fourPlayerOutput = new() { Dock = DockStyle.Fill };
    private readonly TextBox _tesseract = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown _x = Coordinate(0, OverlaySettings.FrameWidth - 1);
    private readonly NumericUpDown _y = Coordinate(0, OverlaySettings.FrameHeight - 1);
    private readonly NumericUpDown _width = Coordinate(1, OverlaySettings.FrameWidth);
    private readonly NumericUpDown _height = Coordinate(1, OverlaySettings.FrameHeight);
    private readonly Label _settingsStatus = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly TextBox _captureStatus = new()
    {
        Text = "キャプチャ対象を選択してください。", ReadOnly = true, Multiline = true,
        ScrollBars = ScrollBars.Vertical, TabStop = false, Dock = DockStyle.Fill
    };
    private bool _commandRunning;
    private bool _exiting;
    private bool _canClose;

    internal MainForm(bool updatesInitialized)
    {
        Text = AppEdition.Name;
        Icon = _appIcon;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(820, 650);
        MinimumSize = new Size(720, 550);

        try { _saved = OverlaySettings.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            _saved = OverlaySettings.Default;
            _settingsStatus.Text = $"設定を読み込めませんでした。既定値を表示しています: {error.Message}";
        }
        _engine = new DesktopEngine(_saved);

        _trayMenu.Items.Add("メイン画面", null, (_, _) => ShowMainWindow());
        _trayMenu.Items.Add("設定…", null, (_, _) => ShowOptions());
        _trayMenu.Items.Add("手動修正", null, async (_, _) => await ManualCorrectionAsync());
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(_updateStatus);
        _trayMenu.Items.Add("終了", null, async (_, _) => await ExitAsync());
        _tray = new NotifyIcon { Icon = _appIcon, Text = AppEdition.Name, ContextMenuStrip = _trayMenu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowMainWindow();
        var canCheckUpdates = updatesInitialized && InstalledUpdates.CanCheck;
        if (canCheckUpdates)
        {
            _checkUpdates = ButtonFor("更新を確認", async () => await PrepareUpdateAsync());
            _installUpdate = ButtonFor("今すぐ更新", async () => await ExitAsync(restartForUpdate: true));
            _installUpdate.Enabled = false;
            _updateCheckStatus = Caption("");
            Shown += async (_, _) => await PrepareUpdateAsync();
        }
        else if (!AppEdition.IsDevelopment && !updatesInitialized && !OverlaySettings.IsPortable)
        {
            SetUpdateStatus("自動更新を初期化できませんでした");
        }
        _optionsDialog = CreateOptionsDialog();
        ShowSavedMatch();
        _autoMode.CheckedChanged += async (_, _) => { if (_autoMode.Checked) await SelectMatchAsync(null); };
        _threePlayer.CheckedChanged += async (_, _) => { if (_threePlayer.Checked) await SelectMatchAsync(true); };
        _fourPlayer.CheckedChanged += async (_, _) => { if (_fourPlayer.Checked) await SelectMatchAsync(false); };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 7
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (var i = 3; i < layout.RowCount; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);

        var choose = ButtonFor("対象ウィンドウを選択", async () => await ChooseCaptureAsync());
        var stop = ButtonFor("キャプチャを停止", async () => await StopCaptureAsync());
        var saveCapture = ButtonFor("キャプチャ画像を保存…", async () => await SaveCaptureAsync());
        layout.Controls.Add(Row(choose, stop, saveCapture, ButtonFor("設定…", ShowOptions),
            Caption("一覧から雀魂のウィンドウを選んでください。")), 0, 0);
        layout.Controls.Add(_captureStatus, 0, 1);
        layout.Controls.Add(_preview, 0, 2);
        layout.Controls.Add(Row(Caption("ポイント範囲（2563 × 1486 基準）"), Caption("X"), _x, Caption("Y"), _y,
            Caption("幅"), _width, Caption("高さ"), _height,
            ButtonFor("既定の範囲", () => SetRegion(ResultRecognizer.DefaultPointRegion)),
            ButtonFor("読み取り範囲を保存", async () => await SaveRegionAsync())), 0, 3);
        layout.Controls.Add(Row(Caption("対局種別"), _autoMode, _threePlayer, _fourPlayer,
            ButtonFor("手動修正", async () => await ManualCorrectionAsync())), 0, 4);
        layout.Controls.Add(_settingsStatus, 0, 5);
        layout.Controls.Add(Caption("メイン画面を閉じてもキャプチャは続きます。終了するにはタスクトレイのメニューを使います。"), 0, 6);

        foreach (var input in new[] { _x, _y, _width, _height })
            input.ValueChanged += (_, _) => _preview.SetRegion(SelectedRegion);
        SetRegion(_saved.Region);
        _sampling.Tick += async (_, _) => await SampleAsync();
        VisibleChanged += (_, _) => { if (!CanPreview) _preview.SetFrame(null); };
        Resize += (_, _) => { if (!CanPreview) _preview.SetFrame(null); };
    }

    private bool CanPreview => Visible && WindowState != FormWindowState.Minimized;
    private PointRegion SelectedRegion => new((int)_x.Value, (int)_y.Value, (int)_width.Value, (int)_height.Value);

    private void SetRegion(PointRegion region)
    {
        _x.Value = region.X;
        _y.Value = region.Y;
        _width.Value = region.Width;
        _height.Value = region.Height;
    }

    /// <summary>Called from a thread pool thread when the app is launched again.</summary>
    internal void ShowFromAnotherLaunch()
    {
        // Throws before the handle exists or after the form closed; the launch is ignored then.
        try { BeginInvoke((Action)ShowMainWindow); }
        catch (InvalidOperationException) { }
    }

    private void ShowMainWindow()
    {
        if (_exiting) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private Form CreateOptionsDialog()
    {
        var dialog = new Form
        {
            Text = $"{AppEdition.Name} — 設定", Icon = _appIcon, AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            ClientSize = new Size(800, 380), MinimumSize = new Size(540, 260), MinimizeBox = false
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Padding = new Padding(12), ColumnCount = 1,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(layout);
        dialog.Controls.Add(scroll);
        layout.Controls.Add(PathRow("三麻の出力先", _threePlayerOutput, ButtonFor("参照…", () => BrowseOutput(_threePlayerOutput))));
        layout.Controls.Add(PathRow("四麻の出力先", _fourPlayerOutput, ButtonFor("参照…", () => BrowseOutput(_fourPlayerOutput))));
        layout.Controls.Add(PathRow("Tesseract", _tesseract, ButtonFor("参照…", BrowseTesseract),
            ButtonFor("Tesseractを導入", async () => await InstallTesseractAsync())));
        if (_checkUpdates is not null && _installUpdate is not null && _updateCheckStatus is not null)
            layout.Controls.Add(Row(_checkUpdates, _installUpdate, _updateCheckStatus));
        layout.Controls.Add(_optionsStatus);
        var close = new Button { Text = "閉じる", AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = Row(ButtonFor("設定を保存", async () => await SaveOptionsAsync()), close);
        footer.Dock = DockStyle.Bottom;
        footer.Padding = new Padding(12, 4, 12, 8);
        footer.WrapContents = false;
        dialog.Controls.Add(footer);
        dialog.CancelButton = close;
        return dialog;
    }

    private void ShowOptions()
    {
        if (_exiting) return;
        if (_optionsDialog.Visible)
        {
            _optionsDialog.Activate();
            return;
        }
        if (_commandRunning) return;

        ShowMainWindow();
        _threePlayerOutput.Text = _saved.ThreePlayerOutputPath;
        _fourPlayerOutput.Text = _saved.FourPlayerOutputPath;
        _tesseract.Text = _saved.TesseractPath;
        _optionsStatus.Text = "";
        _optionsDialog.ShowDialog(this);
    }

    private Task ChooseCaptureAsync() => CommandAsync("キャプチャを開始できません", async () =>
    {
        if (!GraphicsCaptureSession.IsSupported())
            throw new NotSupportedException("この環境では Windows Graphics Capture を利用できません。");

        GraphicsCaptureItem? item;
        using (var dialog = new CaptureWindowDialog { Icon = _appIcon })
        {
            var choice = dialog.ShowDialog(this);
            if (_exiting) return;
            if (choice == DialogResult.OK && dialog.Selection is { } window)
                item = window.CreateItem();
            else if (choice == DialogResult.Retry)
                item = await PickWithWindowsAsync();
            else
                return;
        }
        if (item is null || _exiting) return;
        var status = await Task.Run(() => _engine.StartCapture(item));
        _preview.SetFrame(null);
        SetCaptureStatus(status);
        _sampling.Start();
    });

    private async Task<GraphicsCaptureItem?> PickWithWindowsAsync()
    {
        var picker = new GraphicsCapturePicker();
        InitializeWithWindow.Initialize(picker, Handle);
        return await picker.PickSingleItemAsync();
    }

    private Task StopCaptureAsync() => CommandAsync("キャプチャを停止できません", async () =>
    {
        _sampling.Stop();
        await Task.Run(_engine.StopCapture);
        _preview.SetFrame(null);
        SetCaptureStatus("キャプチャを停止しました。");
    });

    private Task SaveCaptureAsync() => CommandAsync("キャプチャ画像を保存できません", async () =>
    {
        using var dialog = new SaveFileDialog
        {
            Title = "最後にキャプチャした画像を保存",
            Filter = "PNG画像 (*.png)|*.png",
            DefaultExt = "png",
            FileName = $"majsoul-capture-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK || _exiting) return;

        var path = dialog.FileName;
        await Task.Run(() => _engine.SaveCapture(path));
        _settingsStatus.Text = $"キャプチャ画像を保存しました: {path}";
    });

    private Task SaveRegionAsync() => CommandAsync("読み取り範囲を保存できません", async () =>
    {
        var region = SelectedRegion;
        var settings = _saved with { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
        _saved = await Task.Run(() => _engine.SaveSettings(settings));
        _settingsStatus.Text = "読み取り範囲を保存しました。";
    });

    private Task SaveOptionsAsync() => CommandAsync("設定を保存できません", async () =>
    {
        var settings = _saved with
        {
            ThreePlayerOutputPath = _threePlayerOutput.Text,
            FourPlayerOutputPath = _fourPlayerOutput.Text,
            TesseractPath = _tesseract.Text
        };
        _saved = await Task.Run(() => _engine.SaveSettings(settings));
        _optionsStatus.Text = "設定を保存しました。";
    }, _optionsStatus);

    private async Task SelectMatchAsync(bool? threePlayer)
    {
        if (threePlayer == _saved.ManualThreePlayer || _exiting) return;
        await CommandAsync("対局種別を切り替えられません", async () =>
        {
            var (saved, status) = await Task.Run(() => _engine.SelectMatch(threePlayer));
            _saved = saved;
            _settingsStatus.Text = status;
        });
        if (!_exiting) ShowSavedMatch();
    }

    private void ShowSavedMatch()
    {
        _autoMode.Checked = _saved.AutoMatchMode;
        _threePlayer.Checked = _saved.ManualThreePlayer == true;
        _fourPlayer.Checked = _saved.ManualThreePlayer == false;
        _tray.Text = Text = $"{AppEdition.Name} — {_saved.MatchLabel}";
    }

    private Task ManualCorrectionAsync() => CommandAsync("手動修正を保存できません", async () =>
    {
        using var dialog = new Form
        {
            Text = "手動修正", Icon = _appIcon, AutoScaleMode = AutoScaleMode.Dpi, ShowInTaskbar = false,
            StartPosition = Visible ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen,
            ClientSize = new Size(480, 175), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var input = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "雀傑1 673/1200", AccessibleName = "段位とポイント" };
        var save = new Button { Text = "保存", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
        var mode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "手動修正の対局種別",
            Enabled = _saved.AutoMatchMode
        };
        mode.Items.AddRange(["三麻", "四麻"]);
        mode.SelectedIndex = _engine.ActiveThreePlayer is { } three ? (three ? 0 : 1) : -1;
        var destination = Caption("");
        void UpdateDestination()
        {
            bool selected = mode.SelectedIndex >= 0;
            destination.Text = selected ? $"保存先: {_saved.OutputPath(mode.SelectedIndex == 0)}" : "保存先の対局種別を選んでください。";
            save.Enabled = selected && !string.IsNullOrWhiteSpace(input.Text);
        }
        mode.SelectedIndexChanged += (_, _) => UpdateDestination();
        input.TextChanged += (_, _) => UpdateDestination();
        UpdateDestination();
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        dialog.Controls.Add(layout);
        layout.Controls.Add(Caption("段位とポイントを1行で入力してください。"));
        layout.Controls.Add(input);
        layout.Controls.Add(Row(Caption("対局種別"), mode));
        layout.Controls.Add(destination);
        layout.Controls.Add(Row(save, cancel));
        if (dialog.ShowDialog(Visible ? this : null) != DialogResult.OK || _exiting) return;
        var text = input.Text.Trim();
        bool threePlayer = mode.SelectedIndex == 0;
        await Task.Run(() => _engine.Correct(text, threePlayer));
        _settingsStatus.Text = $"手動修正を保存しました。{OverlaySettings.ModeLabel(threePlayer)}の保存先: {_saved.OutputPath(threePlayer)}";
    });

    private async Task CommandAsync(string title, Func<Task> command, Label? status = null)
    {
        if (_commandRunning || _exiting) return;
        _commandRunning = true;
        _autoMode.Enabled = _threePlayer.Enabled = _fourPlayer.Enabled = false;
        await _worker.WaitAsync();
        try
        {
            if (!_exiting) await command();
        }
        catch (Exception error)
        {
            (status ?? _settingsStatus).Text = $"{title}: {error.Message}";
            var owner = _optionsDialog.Visible ? _optionsDialog : Visible ? this : null;
            MessageBox.Show(owner, error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _commandRunning = false;
            _autoMode.Enabled = _threePlayer.Enabled = _fourPlayer.Enabled = !_exiting;
            _worker.Release();
        }
    }

    private async Task SampleAsync()
    {
        if (_commandRunning || _exiting || !_worker.Wait(0)) return;
        try
        {
            var includePreview = CanPreview;
            var sample = await Task.Run(() => _engine.SampleAsync(includePreview, _shutdown.Token));
            if (!_exiting && CanPreview && sample.Preview is { } image)
                _preview.SetFrame(image, sample.Geometry);
            else
                sample.Preview?.Dispose();
            if (!sample.Running)
            {
                _sampling.Stop();
                _preview.SetFrame(null);
            }
            SetCaptureStatus(sample.Status);
        }
        catch (OperationCanceledException) when (_exiting) { }
        catch (Exception error)
        {
            _sampling.Stop();
            await Task.Run(_engine.StopCapture);
            _preview.SetFrame(null);
            SetCaptureStatus($"処理を停止しました。対象を選び直してください: {error.Message}");
        }
        finally { _worker.Release(); }
    }

    private void SetCaptureStatus(string status)
    {
        if (_captureStatus.Text != status) _captureStatus.Text = status;
    }

    private void BrowseOutput(TextBox output)
    {
        using var dialog = new SaveFileDialog
        {
            Title = $"{output.AccessibleName}（OBS用テキスト）", Filter = "テキスト ファイル (*.txt)|*.txt|すべてのファイル (*.*)|*.*",
            FileName = output.Text, OverwritePrompt = false
        };
        if (dialog.ShowDialog(_optionsDialog) == DialogResult.OK) output.Text = dialog.FileName;
    }

    private void BrowseTesseract()
    {
        using var dialog = new OpenFileDialog { Title = "Tesseract の実行ファイル", Filter = "実行ファイル (*.exe)|*.exe" };
        if (dialog.ShowDialog(_optionsDialog) == DialogResult.OK) _tesseract.Text = dialog.FileName;
    }

    private Task InstallTesseractAsync() => CommandAsync("Tesseractを導入できません", async () =>
    {
        _optionsStatus.Text = "Tesseractの導入状況を確認しています…";
        try
        {
            _tesseract.Text = await TesseractSetup.ResolveOrInstallAsync(_tesseract.Text.Trim(), _shutdown.Token);
            _optionsStatus.Text = "Tesseractの英語データを確認しました。「設定を保存」を押してください。";
        }
        catch (OperationCanceledException) when (_exiting) { }
    }, _optionsStatus);

    private async Task PrepareUpdateAsync()
    {
        if (_exiting || _checkUpdates is not { Enabled: true } button || _installUpdate is not { } installButton) return;
        button.Enabled = false;
        SetUpdateStatus("更新を確認しています…");

        var token = _shutdown.Token;
        Task<InstalledUpdates.CheckResult>? check = null;
        var progress = new Progress<int>(percent =>
        {
            if (!_exiting && check is { IsCompleted: false })
                SetUpdateStatus(percent > 0 ? $"更新をダウンロードしています… {percent}%" : "更新をダウンロードしています…");
        });
        _updateCheck = check = Task.Run(() => InstalledUpdates.CheckAsync(progress, token));
        var result = await check;
        if (_exiting || IsDisposed) return;

        if (result.Pending is { } pending)
        {
            SetUpdateStatus($"更新 v{pending.Version} の準備ができました。");
            installButton.Enabled = true;
        }
        else
        {
            SetUpdateStatus(result.Failure switch
            {
                InstalledUpdates.CheckFailure.NetworkTimeout => "更新の通信がタイムアウトしました。「更新を確認」で再試行できます。",
                InstalledUpdates.CheckFailure.Other => "更新を確認できませんでした。もう一度お試しください。",
                _ => "最新版です。"
            });
            button.Enabled = true;
        }
    }

    private void SetUpdateStatus(string status)
    {
        _updateStatus.Text = status;
        _updateStatus.Available = true;
        if (_updateCheckStatus is not null) _updateCheckStatus.Text = status;
    }

    private InstalledUpdates.PendingUpdate? PreparedUpdate =>
        _updateCheck is { IsCompletedSuccessfully: true } check ? check.Result.Pending : null;

    private async Task ExitAsync(bool restartForUpdate = false)
    {
        if (_exiting) return;
        if (restartForUpdate)
        {
            if (PreparedUpdate is not { } pending) return;
            var confirmed = MessageBox.Show(_optionsDialog,
                $"v{pending.Version} に更新します。アプリを終了し、インストール後に再起動します。未保存の変更は失われます。",
                "今すぐ更新", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (confirmed != DialogResult.OK || _exiting) return;
            if (_commandRunning)
            {
                SetUpdateStatus("設定などの操作が完了してから、更新を開始してください。");
                return;
            }

            // Start the updater before shutting down so that a scheduling failure leaves the app running.
            if (!pending.TryScheduleOnExit(restart: true))
            {
                SetUpdateStatus("更新を開始できませんでした。別の雀魂段位メーターが起動していないか確認し、再試行してください。");
                return;
            }
        }

        _exiting = true;
        if (_optionsDialog.Visible) _optionsDialog.Close();
        _tray.Visible = false;
        _sampling.Stop();
        _shutdown.Cancel();
        await _worker.WaitAsync();
        try { await Task.Run(_engine.StopCapture); }
        finally
        {
            _worker.Release();
            // Never wait for a network request or an in-progress download at exit.
            if (!restartForUpdate)
                PreparedUpdate?.TryScheduleOnExit(restart: false);
            _canClose = true;
            Close();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!_canClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _optionsDialog.Dispose();
            _tray.Dispose();
            _trayMenu.Dispose();
            _sampling.Dispose();
            _shutdown.Dispose();
            _worker.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) _appIcon.Dispose();
    }

    private static NumericUpDown Coordinate(int minimum, int maximum) => new() { Minimum = minimum, Maximum = maximum, Width = 61 };

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };

    private static Button ButtonFor(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => action();
        return button;
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        row.Controls.AddRange(controls);
        return row;
    }

    private static TableLayoutPanel PathRow(string title, TextBox path, params Button[] buttons)
    {
        var row = new TableLayoutPanel { ColumnCount = 2 + buttons.Length, Dock = DockStyle.Fill, AutoSize = true };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.Controls.Add(Caption(title), 0, 0);
        row.Controls.Add(path, 1, 0);
        for (var i = 0; i < buttons.Length; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.Controls.Add(buttons[i], i + 2, 0);
        }
        path.AccessibleName = title;
        return row;
    }
}
