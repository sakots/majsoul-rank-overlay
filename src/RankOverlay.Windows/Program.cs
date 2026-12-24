using Velopack;

namespace RankOverlay.Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Velopack install hooks run and exit here, so they never count as a second launch.
        bool updatesInitialized = !AppEdition.IsDevelopment && InitializeUpdates(args);
        using var instance = SingleInstance.Acquire(AppEdition.ProfileDirectoryName);
        if (instance is null) return;

        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        var form = new MainForm(updatesInitialized);
        instance.OnActivate(form.ShowFromAnotherLaunch);
        Application.Run(form);
    }

    private static bool InitializeUpdates(string[] args)
    {
        try
        {
            VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
            return true;
        }
        catch (Exception error) when (args.Length == 0)
        {
            // Fail open for normal startup, but do not open the app if an installer hook fails.
            InstalledUpdates.LogFailure("Velopack startup failed.", error);
            return false;
        }
    }
}
