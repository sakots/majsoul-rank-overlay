using System.Diagnostics;

namespace RankOverlay.Windows;

internal static class TesseractSetup
{
    private const string ExecutableName = "tesseract.exe";

    internal static async Task<string> ResolveOrInstallAsync(string configuredPath, CancellationToken cancellationToken)
    {
        var executable = FindExecutable(configuredPath);
        if (executable is null)
        {
            var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "winget.exe");
            if (!File.Exists(winget))
                throw new InvalidOperationException("WinGetが見つかりません。App Installerを導入するか、Tesseractを手動で導入して「参照…」から指定してください。");

            var startInfo = new ProcessStartInfo(winget) { UseShellExecute = false };
            foreach (var argument in new[] { "install", "--id", "UB-Mannheim.TesseractOCR", "--exact", "--source", "winget", "--interactive" })
                startInfo.ArgumentList.Add(argument);
            using var installer = Process.Start(startInfo)!;
            await installer.WaitForExitAsync(cancellationToken);
            if (installer.ExitCode != 0)
                throw new InvalidOperationException($"WinGetが正常に完了しませんでした（0x{installer.ExitCode:X8}）。すでに導入済みの場合は「参照…」から指定してください。");

            executable = FindExecutable(configuredPath)
                ?? throw new InvalidOperationException("Tesseractの導入先を検出できませんでした。「参照…」から tesseract.exe を指定してください。");
        }

        var check = new ProcessStartInfo(executable, "--list-langs")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        using var tesseract = Process.Start(check)!;
        var languages = await tesseract.StandardOutput.ReadToEndAsync(cancellationToken);
        await tesseract.WaitForExitAsync(cancellationToken);
        if (tesseract.ExitCode != 0 || !languages.Split('\n').Any(line => line.Trim() == "eng"))
            throw new InvalidOperationException("Tesseractの英語データ（eng）を確認できません。導入時に英語データを追加してください。");
        return executable;
    }

    private static string? FindExecutable(string configuredPath)
    {
        if (Path.IsPathFullyQualified(configuredPath) && File.Exists(configuredPath)) return configuredPath;
        var directories = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tesseract-OCR"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Tesseract-OCR")
        };
        var searchPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        foreach (var directory in directories.Concat(searchPath))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            var path = Path.Combine(directory, ExecutableName);
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
