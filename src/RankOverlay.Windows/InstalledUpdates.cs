using System.Diagnostics;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace RankOverlay.Windows;

internal static class InstalledUpdates
{
    private const string PackageId = "MajsoulRankOverlay.App";
    private const string Channel = "win-x64";
    private const string Repository = "https://github.com/sakots/majsoul-rank-overlay";

    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);

    internal enum CheckFailure { None, NetworkTimeout, Other }
    internal readonly record struct CheckResult(PendingUpdate? Pending, CheckFailure Failure = CheckFailure.None);

    internal static bool CanCheck => GetInstalledLocator() is not null;

    private static IVelopackLocator? GetInstalledLocator()
    {
        if (OverlaySettings.IsPortable) return null;
        var locator = VelopackLocator.Current;
        return locator.CurrentlyInstalledVersion is not null && !locator.IsPortable && IsAppId(locator.AppId) ? locator : null;
    }

    internal static async Task<CheckResult> CheckAsync(IProgress<int> downloadProgress, CancellationToken cancellationToken)
    {
        using var checkDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            if (cancellationToken.IsCancellationRequested || GetInstalledLocator() is not { } locator) return default;

            var downloader = new UpdateDownloader(checkDeadline.Token, NetworkTimeout);
            var manager = new UpdateManager(new GithubSource(Repository, accessToken: null, prerelease: false, downloader),
                new UpdateOptions { ExplicitChannel = Channel }, locator);

            // Prefer a prepared update: a failed superseding download can remove it from Velopack's cache.
            if (manager.UpdatePendingRestart is { } cached && IsStableAppPackage(cached))
                return new(new PendingUpdate(manager, cached));

            checkDeadline.CancelAfter(NetworkTimeout);
            var update = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
            checkDeadline.CancelAfter(Timeout.InfiniteTimeSpan);
            if (update is null || cancellationToken.IsCancellationRequested) return default;
            if (!IsStableAppPackage(update.TargetFullRelease))
                throw new InvalidDataException("The update feed did not provide the expected stable package.");

            downloadProgress.Report(0);
            await manager.DownloadUpdatesAsync(update, downloadProgress.Report, cancellationToken).ConfigureAwait(false);
            if (manager.UpdatePendingRestart is not { } prepared || !IsStableAppPackage(prepared))
                throw new InvalidDataException("The downloaded package was not staged for installation.");
            return new(new PendingUpdate(manager, prepared));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return default; }
        catch (Exception error)
        {
            LogFailure("Could not prepare an update.", error);
            var failure = error is TimeoutException || (error is OperationCanceledException && checkDeadline.IsCancellationRequested)
                ? CheckFailure.NetworkTimeout
                : CheckFailure.Other;
            return new(null, failure);
        }
    }

    internal static void LogFailure(string message, Exception error)
    {
        if (VelopackLocator.IsCurrentSet)
            VelopackLocator.Current.Log.Log(VelopackLogLevel.Warning, message, error);
        else
            Trace.TraceWarning("{0} {1}", message, error);
    }

    private static bool IsAppId(string? appId) => string.Equals(appId, PackageId, StringComparison.OrdinalIgnoreCase);

    private static bool IsStableAppPackage(VelopackAsset asset) => IsAppId(asset.PackageId) && !asset.Version.IsPrerelease;

    internal sealed class PendingUpdate(UpdateManager manager, VelopackAsset package)
    {
        internal SemanticVersion Version => package.Version;

        internal bool TryScheduleOnExit(bool restart)
        {
            try
            {
                // Velopack can forcibly stop other instances under the install root when applying.
                // Leave the package staged if another installed instance is still running.
                if (Environment.ProcessPath is not { } executable || AnotherInstanceIsRunning(executable)) return false;
                manager.WaitExitThenApplyUpdates(package, silent: !restart, restart: restart);
                return true;
            }
            catch (Exception error)
            {
                LogFailure("Could not schedule the update on exit.", error);
                return false;
            }
        }

        private static bool AnotherInstanceIsRunning(string executable)
        {
            var instances = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            try
            {
                foreach (var instance in instances)
                {
                    if (instance.Id != Environment.ProcessId && !instance.HasExited &&
                        string.Equals(instance.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
            finally
            {
                foreach (var instance in instances) instance.Dispose();
            }
        }
    }
}
