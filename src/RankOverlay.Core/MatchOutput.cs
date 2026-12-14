namespace RankOverlay;

public sealed class MatchOutput(string basePath, bool threePlayer)
{
    private string _basePath = basePath;
    private bool _threePlayer = threePlayer;
    private OverlayWriter _writer = new(FilePath(basePath, threePlayer));
    private bool _awaitingNextMatch;

    public static string FilePath(string basePath, bool threePlayer)
    {
        var suffix = threePlayer ? "-3" : "-4";
        return Path.Combine(Path.GetDirectoryName(basePath)!,
            Path.GetFileNameWithoutExtension(basePath) + suffix + Path.GetExtension(basePath));
    }

    public void Configure(string basePath, bool threePlayer)
    {
        var switchedMode = threePlayer != _threePlayer;
        if (!switchedMode && string.Equals(_basePath, basePath, StringComparison.OrdinalIgnoreCase)) return;
        _writer = new OverlayWriter(FilePath(basePath, threePlayer));
        _awaitingNextMatch |= switchedMode;
        _basePath = basePath;
        _threePlayer = threePlayer;
    }

    public void Observe(FrameReading? reading, TimeSpan timestamp)
    {
        if (_awaitingNextMatch)
        {
            if (reading is not { IsResultScreen: false }) return;
            _awaitingNextMatch = false;
        }
        _writer.Observe(reading, timestamp);
    }

    public void Correct(string text) => _writer.Correct(text);
}
