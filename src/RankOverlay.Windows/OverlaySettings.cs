using System.Text.Json;
using PointRegion = SixLabors.ImageSharp.Rectangle;

namespace RankOverlay.Windows;

internal sealed record OverlaySettings(string OutputPath, string TesseractPath, int X, int Y, int Width, int Height, bool ThreePlayer = false)
{
    internal const int FrameWidth = 2563;
    internal const int FrameHeight = 1486;
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MajsoulRankOverlay");
    private static readonly string SettingsPath = Path.Combine(SettingsDirectory, "settings.json");

    internal PointRegion Region => new(X, Y, Width, Height);
    internal string ActiveOutputPath => MatchOutput.FilePath(OutputPath, ThreePlayer);
    internal string MatchLabel => ThreePlayer ? "三麻" : "四麻";

    internal static OverlaySettings Default
    {
        get
        {
            var region = ResultRecognizer.DefaultPointRegion;
            return new(Path.Combine(SettingsDirectory, "rank.txt"), "tesseract.exe",
                region.X, region.Y, region.Width, region.Height);
        }
    }

    internal static OverlaySettings Load()
    {
        try
        {
            using var file = File.OpenRead(SettingsPath);
            var options = JsonSerializer.Deserialize<OverlaySettings>(file)
                ?? throw new InvalidDataException("設定ファイルが空です。");
            return options.Validate();
        }
        catch (FileNotFoundException) { return Default; }
        catch (DirectoryNotFoundException) { return Default; }
    }

    internal OverlaySettings Validate()
    {
        var output = OutputPath?.Trim();
        if (string.IsNullOrEmpty(output) || !Path.IsPathFullyQualified(output) ||
            Path.EndsInDirectorySeparator(output) || Directory.Exists(output))
            throw new ArgumentException("出力先にはテキストファイルのフルパスを指定してください。");
        var tesseract = TesseractPath?.Trim();
        if (string.IsNullOrEmpty(tesseract))
            throw new ArgumentException("Tesseract の実行ファイルを指定してください。");
        if (X < 0 || Y < 0 || Width <= 0 || Height <= 0 || X > FrameWidth - Width || Y > FrameHeight - Height)
            throw new ArgumentException("ポイントの読み取り範囲をプレビュー内に収めてください。");
        return this with { OutputPath = Path.GetFullPath(output), TesseractPath = tesseract };
    }

    internal void Save()
    {
        Directory.CreateDirectory(SettingsDirectory);
        var temporary = Path.Combine(SettingsDirectory, Path.GetRandomFileName());
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(file, this);
            File.Move(temporary, SettingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
