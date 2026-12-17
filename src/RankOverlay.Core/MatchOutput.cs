namespace RankOverlay;

public sealed class MatchOutput(string threePath, string fourPath, bool? manualThreePlayer)
{
    private string _threePath = threePath;
    private string _fourPath = fourPath;
    private bool? _manualThreePlayer = manualThreePlayer;
    private OverlayWriter _three = new(threePath, true);
    private OverlayWriter _four = new(fourPath, false);
    private bool _awaitingNextMatch;
    private bool _resultOpen;
    private bool? _detectedThreePlayer;
    private TimeSpan _modeSeenAt;

    public bool? ActiveThreePlayer => _manualThreePlayer ?? _detectedThreePlayer;

    public void Configure(string threePath, string fourPath, bool? manualThreePlayer)
    {
        if (!string.Equals(_threePath, threePath, StringComparison.OrdinalIgnoreCase))
            (_threePath, _three) = (threePath, new OverlayWriter(threePath, true));
        if (!string.Equals(_fourPath, fourPath, StringComparison.OrdinalIgnoreCase))
            (_fourPath, _four) = (fourPath, new OverlayWriter(fourPath, false));
        if (manualThreePlayer == _manualThreePlayer) return;
        _manualThreePlayer = manualThreePlayer;
        _detectedThreePlayer = null;
        _awaitingNextMatch = true;
    }

    public void ResetCapture(TimeSpan timestamp)
    {
        _detectedThreePlayer = null;
        Observe(null, timestamp);
    }

    public void Observe(FrameReading? reading, TimeSpan timestamp, bool? detectedThreePlayer = null)
    {
        if (reading is { IsResultScreen: false })
        {
            if (_resultOpen) _detectedThreePlayer = null;
            _resultOpen = false;
            _awaitingNextMatch = false;
            if (_manualThreePlayer is null && detectedThreePlayer.HasValue)
            {
                _detectedThreePlayer = detectedThreePlayer;
                _modeSeenAt = timestamp;
            }
        }
        if (!_resultOpen && timestamp - _modeSeenAt >= TimeSpan.FromSeconds(30))
            _detectedThreePlayer = null;

        if (reading is { IsResultScreen: true })
        {
            _resultOpen = true;
            if (_awaitingNextMatch) return;
            if (_manualThreePlayer is null)
                _detectedThreePlayer ??= detectedThreePlayer;
            if (ActiveThreePlayer is { } mode)
                Writer(mode).Observe(reading, timestamp);
        }
        else
        {
            _three.Observe(reading, timestamp);
            _four.Observe(reading, timestamp);
        }
    }

    public void Correct(string text, bool threePlayer) => Writer(threePlayer).Correct(text);

    private OverlayWriter Writer(bool threePlayer) => threePlayer ? _three : _four;
}
