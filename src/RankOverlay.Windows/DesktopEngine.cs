using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;

namespace RankOverlay.Windows;

internal sealed class DesktopEngine(OverlaySettings settings)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private OverlaySettings _settings = settings;
    private readonly MatchOutput _writer = new(settings.ActiveOutputPath, settings.ThreePlayer);
    private ResultRecognizer? _recognizer;
    private WindowsCapture? _capture;

    // The form serializes all calls, including manual correction and option changes.
    internal string StartCapture(GraphicsCaptureItem item)
    {
        var capture = new WindowsCapture(item);
        StopCapture();
        _capture = capture;
        return $"キャプチャを開始しました: {capture.Name}";
    }

    internal void StopCapture()
    {
        var capture = _capture;
        _capture = null;
        _writer.Observe(null, _clock.Elapsed);
        capture?.Dispose();
    }

    internal OverlaySettings SaveSettings(OverlaySettings settings)
    {
        settings = settings.Validate();
        settings.Save();
        _writer.Configure(settings.ActiveOutputPath, settings.ThreePlayer);
        if (_settings.Region != settings.Region || _settings.TesseractPath != settings.TesseractPath)
            _writer.Observe(null, _clock.Elapsed);
        if (_settings.TesseractPath != settings.TesseractPath)
            _recognizer = null;
        _settings = settings;
        return settings;
    }

    internal void Correct(string text) => _writer.Correct(text);

    internal void SaveCapture(string path)
    {
        var capture = _capture ?? throw new InvalidOperationException("先にキャプチャ対象のウィンドウを選んでください。");
        capture.SaveLastSample(path);
    }

    internal async Task<Sample> SampleAsync(bool includePreview, CancellationToken cancellationToken)
    {
        var capture = _capture!;
        if (capture.IsClosed) return CaptureClosed();

        var timestamp = _clock.Elapsed;
        Bitmap? preview = null;
        try
        {
            var frame = capture.ReadLatest(includePreview, out preview);
            if (frame is null)
            {
                if (capture.IsClosed) return CaptureClosed();
                _writer.Observe(null, timestamp);
                return new(true, null, "新しい映像を待っています。映像が戻らない場合は対象ウィンドウを確認してください。");
            }

            var geometry = FrameGeometry.Detect(frame);
            FrameReading reading;
            try
            {
                _recognizer ??= new ResultRecognizer(_settings.TesseractPath, Path.Combine(AppContext.BaseDirectory, "templates"));
                (reading, geometry) = await _recognizer.ReadWithGeometryAsync(frame, geometry, _settings.Region, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                _writer.Observe(null, timestamp);
                return new(true, preview, $"読み取りエラー: {error.Message}\r\nTesseract の設定とテンプレートを確認してください。", geometry);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (capture.IsClosed)
            {
                preview?.Dispose();
                return CaptureClosed();
            }
            try
            {
                _writer.Observe(reading, timestamp);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return new(true, preview, $"出力先に保存できません: {error.Message}", geometry);
            }

            var status = reading.Result is { } result
                ? $"読み取り候補: {result.Rank} {result.Points}/{result.Limit}（確定した値だけを保存します）"
                : reading.IsResultScreen
                    ? "段位・ポイントを確定できません。表示は維持します。必要に応じて読み取り範囲を確認してください。"
                    : $"結果画面を待っています: {capture.Name}\r\n終局後は「終局」と「確認」がプレビューに映っているか確認してください。";
            return new(true, preview, status, geometry);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or SharpGen.Runtime.SharpGenException)
        {
            preview?.Dispose();
            StopCapture();
            return new(false, null,
                $"キャプチャを停止しました。ウィンドウを選び直してください: {error.InnerException?.Message ?? error.Message}");
        }
        catch
        {
            preview?.Dispose();
            throw;
        }
    }

    private Sample CaptureClosed()
    {
        StopCapture();
        return new(false, null, "対象ウィンドウが閉じられました。キャプチャ対象を選び直してください。");
    }

    internal readonly record struct Sample(bool Running, Bitmap? Preview, string Status, FrameGeometry Geometry = default);
}
