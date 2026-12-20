using System.Text.Json;
using PointRegion = SixLabors.ImageSharp.Rectangle;

namespace RankOverlay.Windows;

internal sealed record OverlaySettings(string ThreePlayerOutputPath, string FourPlayerOutputPath, string TesseractPath,
    int X, int Y, int Width, int Height, bool ThreePlayer = false, bool AutoMatchMode = false)
{
    internal const int FrameWidth = 2563;
    internal const int FrameHeight = 1486;
    internal static bool IsPortable { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    private static readonly string SettingsDirectory = IsPortable
        ? Path.Combine(AppContext.BaseDirectory, "data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppEdition.ProfileDirectoryName);
    private static readonly string SettingsPath = Path.Combine(SettingsDirectory, "settings.json");
    private static readonly string DefaultThreePlayerOutput = Path.Combine(SettingsDirectory, "rank-3.txt");
    private static readonly string DefaultFourPlayerOutput = Path.Combine(SettingsDirectory, "rank-4.txt");

    internal PointRegion Region => new(X, Y, Width, Height);
    internal bool? ManualThreePlayer => AutoMatchMode ? null : ThreePlayer;
    internal string OutputPath(bool threePlayer) => threePlayer ? ThreePlayerOutputPath : FourPlayerOutputPath;
    internal string MatchLabel => AutoMatchMode ? "自動" : ModeLabel(ThreePlayer);
    internal static string ModeLabel(bool threePlayer) => threePlayer ? "三麻" : "四麻";

    internal static OverlaySettings Default
    {
        get
        {
            var region = ResultRecognizer.DefaultPointRegion;
            return new(DefaultThreePlayerOutput, DefaultFourPlayerOutput, "tesseract.exe",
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
            // Upgrade the old default without changing a manually positioned region.
            if (options.Region == new PointRegion(2140, 724, 218, 43))
            {
                var region = ResultRecognizer.DefaultPointRegion;
                options = options with { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
            }
            return (options with
            {
                ThreePlayerOutputPath = ResolveOutputPath(options.ThreePlayerOutputPath ?? DefaultThreePlayerOutput),
                FourPlayerOutputPath = ResolveOutputPath(options.FourPlayerOutputPath ?? DefaultFourPlayerOutput)
            }).Validate();
        }
        catch (FileNotFoundException) { return Default; }
        catch (DirectoryNotFoundException) { return Default; }
    }

    internal OverlaySettings Validate()
    {
        var threeOutput = ValidateOutputPath(ThreePlayerOutputPath, "三麻");
        var fourOutput = ValidateOutputPath(FourPlayerOutputPath, "四麻");
        if (string.Equals(threeOutput, fourOutput, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("三麻と四麻には別々の出力ファイルを指定してください。");
        var tesseract = TesseractPath?.Trim();
        if (string.IsNullOrEmpty(tesseract))
            throw new ArgumentException("Tesseract の実行ファイルを指定してください。");
        if (X < 0 || Y < 0 || Width <= 0 || Height <= 0 || X > FrameWidth - Width || Y > FrameHeight - Height)
            throw new ArgumentException("ポイントの読み取り範囲をプレビュー内に収めてください。");
        return this with { ThreePlayerOutputPath = threeOutput, FourPlayerOutputPath = fourOutput, TesseractPath = tesseract };
    }

    private static string ValidateOutputPath(string path, string mode)
    {
        var output = path.Trim();
        if (!Path.IsPathFullyQualified(output) || Path.EndsInDirectorySeparator(output) || Directory.Exists(output))
            throw new ArgumentException($"{mode}の出力先にはテキストファイルのフルパスを指定してください。");
        return Path.GetFullPath(output);
    }

    private static string ResolveOutputPath(string path) =>
        IsPortable && !Path.IsPathRooted(path) ? Path.GetFullPath(path, SettingsDirectory) : path;

    private static string PortableOutputPath(string path)
    {
        var relative = Path.GetRelativePath(SettingsDirectory, path);
        return Path.IsPathRooted(relative) || relative == ".." ||
               relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? path : relative;
    }

    internal void Save()
    {
        var stored = IsPortable ? this with
        {
            ThreePlayerOutputPath = PortableOutputPath(ThreePlayerOutputPath),
            FourPlayerOutputPath = PortableOutputPath(FourPlayerOutputPath)
        } : this;
        Directory.CreateDirectory(SettingsDirectory);
        var temporary = Path.Combine(SettingsDirectory, Path.GetRandomFileName());
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(file, stored);
            File.Move(temporary, SettingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
