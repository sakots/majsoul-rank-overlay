namespace RankOverlay;

public sealed class MatchOutput(string threePath, string fourPath, bool? manualThreePlayer)
{
    private static readonly TimeSpan ModeRetention = TimeSpan.FromMinutes(1);
    private string _threePath = threePath;
    private string _fourPath = fourPath;
    private bool? _manualThreePlayer = manualThreePlayer;
    private OverlayWriter _three = new(threePath, true);
    private OverlayWriter _four = new(fourPath, false);
    private bool _awaitingNextMatch;
    private bool _resultOpen;
    private bool _missedResultFrame;
    private bool _resultSaved;
    private RankResult? _candidate;
    private TimeSpan _candidateSince;
    private bool _candidateStable;
    private bool? _candidateBadgeMode;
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
        // Only an unsaved result from automatic mode may be routed by a manual switch.
        _awaitingNextMatch = !(_manualThreePlayer is null && manualThreePlayer.HasValue &&
            _resultOpen && !_resultSaved && !_awaitingNextMatch);
        _manualThreePlayer = manualThreePlayer;
        _detectedThreePlayer = null;
    }

    public void ResetCapture(TimeSpan timestamp)
    {
        _detectedThreePlayer = null;
        Observe(null, timestamp);
    }

    public void Observe(FrameReading? reading, TimeSpan timestamp, bool? detectedThreePlayer = null, bool? badgeThreePlayer = null)
    {
        if (reading is { IsResultScreen: false })
        {
            // One missed result frame during the animation is not a new match.
            if (!_resultOpen || _missedResultFrame)
            {
                if (_resultOpen) _detectedThreePlayer = null;
                _resultOpen = false;
                _resultSaved = false;
                _awaitingNextMatch = false;
                if (_manualThreePlayer is null && detectedThreePlayer.HasValue)
                {
                    _detectedThreePlayer = detectedThreePlayer;
                    _modeSeenAt = timestamp;
                }
            }
            _missedResultFrame = _resultOpen;
        }
        else
        {
            _missedResultFrame = false;
        }
        if (!_resultOpen && timestamp - _modeSeenAt >= ModeRetention)
            _detectedThreePlayer = null;

        if (reading is not { IsResultScreen: true } resultScreen)
        {
            _candidate = null;
            _candidateStable = false;
            _candidateBadgeMode = null;
            return;
        }

        if (!_awaitingNextMatch && !_resultSaved && _manualThreePlayer is null && detectedThreePlayer.HasValue &&
            (!_resultOpen || !_detectedThreePlayer.HasValue))
            _detectedThreePlayer = detectedThreePlayer;
        _resultOpen = true;
        if (_awaitingNextMatch || _resultSaved) return;
        if (_candidate != resultScreen.Result)
        {
            _candidate = resultScreen.Result;
            _candidateSince = timestamp;
            _candidateStable = false;
        }
        else if (_candidate is not null && timestamp - _candidateSince >= TimeSpan.FromSeconds(1))
        {
            _candidateStable = true;
        }
        var confirmedBadgeMode = _candidateStable && _candidateBadgeMode == badgeThreePlayer ? badgeThreePlayer : null;
        _candidateBadgeMode = badgeThreePlayer;
        TryPublishReadyResult(confirmedBadgeMode);
    }

    public bool TryPublishReadyResult() => TryPublishReadyResult(null);

    private bool TryPublishReadyResult(bool? badgeMode)
    {
        if (_awaitingNextMatch || _resultSaved || !_candidateStable || _candidate is not { } result ||
            (ActiveThreePlayer ?? badgeMode) is not { } mode) return false;

        Writer(mode).Save(result);
        if (_manualThreePlayer is null) _detectedThreePlayer = mode;
        _resultSaved = true;
        return true;
    }

    public void Correct(string text, bool threePlayer) => Writer(threePlayer).Correct(text);

    private OverlayWriter Writer(bool threePlayer) => threePlayer ? _three : _four;
}
