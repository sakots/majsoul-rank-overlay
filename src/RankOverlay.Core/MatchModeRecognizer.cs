using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;

namespace RankOverlay;

public sealed class MatchModeRecognizer(string templateDirectory)
{
    // Crop only 三人 / 四人, excluding the rank room and 東 / 南 labels.
    private const int Width = 82;
    private const int Height = 48;
    private const int HorizontalTolerance = 12;
    private const int VerticalTolerance = 2;
    private const int SampleWidth = Width + 2 * HorizontalTolerance;
    private const int SampleHeight = Height + 2 * VerticalTolerance;
    private static readonly Rectangle Region = new(245 - HorizontalTolerance, 296 - VerticalTolerance, SampleWidth, SampleHeight);
    private readonly bool[] _three = Load(Path.Combine(templateDirectory, "match-mode", "three-player.png"));
    private readonly bool[] _four = Load(Path.Combine(templateDirectory, "match-mode", "four-player.png"));

    public bool? ReadThreePlayer(Image<Rgb24> frame, FrameGeometry geometry, bool resultScreen = false)
    {
        if (!geometry.Reference.Contains(Region)) return null;
        var patch = geometry.ToFrame(Region);
        var dx = patch.Width / SampleWidth;
        var dy = patch.Height / SampleHeight;
        Span<bool> samples = stackalloc bool[SampleWidth * SampleHeight];
        // The game darkens the table UI to roughly 30% brightness on the result screen.
        int red = resultScreen ? 44 : 145;
        int redGreen = resultScreen ? 4 : 14;
        int greenBlue = resultScreen ? 8 : 25;
        for (int y = 0; y < SampleHeight; y++)
        {
            var row = frame.DangerousGetPixelRowMemory((int)(patch.Y + (y + 0.5f) * dy)).Span;
            for (int x = 0; x < SampleWidth; x++)
                samples[y * SampleWidth + x] = IsGold(row[(int)(patch.X + (x + 0.5f) * dx)], red, redGreen, greenBlue);
        }

        double three = BestDistance(samples, _three);
        double four = BestDistance(samples, _four);
        const double maxDistance = 0.24;
        const double margin = 0.10;
        if (three <= maxDistance && four - three >= margin) return true;
        if (four <= maxDistance && three - four >= margin) return false;
        return null;
    }

    private static double BestDistance(ReadOnlySpan<bool> samples, bool[] template)
    {
        double best = 1;
        for (int dy = 0; dy <= 2 * VerticalTolerance; dy++)
        for (int dx = 0; dx <= 2 * HorizontalTolerance; dx++)
        {
            int ink = 0, different = 0;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    bool actual = samples[(dy + y) * SampleWidth + dx + x];
                    bool expected = template[y * Width + x];
                    ink += (actual ? 1 : 0) + (expected ? 1 : 0);
                    if (actual != expected) different++;
                }
            }
            // Background agreement is not evidence; normalize by total ink only.
            if (ink > 0) best = Math.Min(best, (double)different / ink);
        }
        return best;
    }

    private static bool[] Load(string path)
    {
        using var image = Image.Load<Rgb24>(path);
        if (image.Size != new Size(Width, Height))
            throw new InvalidDataException($"Unexpected match label template size: {path}");
        var mask = new bool[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            var row = image.DangerousGetPixelRowMemory(y).Span;
            for (int x = 0; x < Width; x++)
                mask[y * Width + x] = IsGold(row[x]);
        }
        return mask;
    }

    private static bool IsGold(Rgb24 pixel, int red = 145, int redGreen = 14, int greenBlue = 25) =>
        pixel.R >= red && pixel.R - pixel.G >= redGreen && pixel.G - pixel.B >= greenBlue;
}
