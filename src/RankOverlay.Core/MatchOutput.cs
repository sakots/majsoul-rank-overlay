namespace RankOverlay;

public sealed class MatchOutput(string outputPath, bool threePlayer)
{
    private string _outputPath = outputPath;
    private bool _threePlayer = threePlayer;
    private OverlayWriter _writer = new(outputPath, threePlayer);
    private bool _awaitingNextMatch;

    public void Configure(string outputPath, bool threePlayer)
    {
        var switchedMode = threePlayer != _threePlayer;
        if (!switchedMode && string.Equals(_outputPath, outputPath, StringComparison.OrdinalIgnoreCase)) return;
        _writer = new OverlayWriter(outputPath, threePlayer);
        _awaitingNextMatch |= switchedMode;
        _outputPath = outputPath;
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
