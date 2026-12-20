namespace RankOverlay.Windows;

internal static class AppEdition
{
    internal static bool IsDevelopment { get; } =
#if DISTRIBUTION_BUILD
        false;
#else
        true;
#endif

    internal static string Name => IsDevelopment ? "雀魂段位メーター（開発版）" : "雀魂段位メーター";
    internal static string ProfileDirectoryName => IsDevelopment ? "MajsoulRankOverlay.Dev" : "MajsoulRankOverlay";
}
