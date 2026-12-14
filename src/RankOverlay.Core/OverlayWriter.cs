namespace RankOverlay;

public sealed record RankResult(string Rank, int Points, int Limit);

public readonly record struct FrameReading(bool IsResultScreen, RankResult? Result);

public sealed class OverlayWriter(string path, bool threePlayer)
{
    private readonly string destination = Path.GetFullPath(path);
    private readonly string matchLabel = threePlayer ? "三麻" : "四麻";
    private RankResult? candidate;
    private TimeSpan candidateSince;
    private bool saved;

    public void Observe(FrameReading? reading, TimeSpan timestamp)
    {
        if (reading is { IsResultScreen: false })
        {
            candidate = null;
            saved = false;
            return;
        }

        if (saved) return;
        var result = reading?.Result;
        if (candidate != result)
        {
            candidate = result;
            candidateSince = timestamp;
            return;
        }

        if (result is null || timestamp - candidateSince < TimeSpan.FromSeconds(1)) return;
        Save(FormattableString.Invariant($"{result.Rank} {result.Points}/{result.Limit}"));
        saved = true;
    }

    public void Correct(string text)
    {
        if (text.Contains('\r') || text.Contains('\n'))
            throw new ArgumentException("段位とポイントを1行で入力してください。", nameof(text));

        text = text.Trim();
        if (text.StartsWith("三麻", StringComparison.Ordinal) || text.StartsWith("四麻", StringComparison.Ordinal))
            text = text[2..].TrimStart();
        if (text.Length == 0)
            throw new ArgumentException("段位とポイントを1行で入力してください。", nameof(text));
        Save(text);
    }

    private void Save(string rankAndPoints)
    {
        var text = $"{matchLabel} {rankAndPoints}";
        if (File.Exists(destination) && File.ReadAllText(destination) == text) return;
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
