using Velopack;

namespace RankOverlay.Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool updatesInitialized;
        try
        {
            VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
            updatesInitialized = true;
        }
        catch (Exception error) when (args.Length == 0)
        {
            // Fail open for normal startup, but do not open the app if an installer hook fails.
            InstalledUpdates.LogFailure("Velopack startup failed.", error);
            updatesInitialized = false;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(updatesInitialized));
    }
}
