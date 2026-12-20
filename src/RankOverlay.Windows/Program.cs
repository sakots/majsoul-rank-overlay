using Velopack;

namespace RankOverlay.Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool updatesInitialized = !AppEdition.IsDevelopment && InitializeUpdates(args);
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        Application.Run(new MainForm(updatesInitialized));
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
