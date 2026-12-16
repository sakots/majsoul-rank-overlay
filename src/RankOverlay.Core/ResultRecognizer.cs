using System.Diagnostics;
using System.Globalization;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace RankOverlay;

public sealed class ResultRecognizer
{
    private const int OcrBorder = 10;

    // Normalized RMSE thresholds leave room for resizing without accepting the nearest badge by default.
    private const double TitleError = 0.22;
    private const double ConfirmError = 0.10;
    private const double BadgeError = 0.07;
    private const double BadgeMargin = 0.06;

    private static readonly Rectangle TitleRegion = new(1200, 125, 146, 80);
    private static readonly Rectangle ConfirmRegion = new(2180, 1320, 315, 90);
    private static readonly Rectangle BadgeRegion = new(1670, 594, 320, 355);
    // The two registered ranks have an unlit leftmost star, which lies outside the emblem crop.
    private static readonly Rectangle LeftStarRegion = new(1588, 749, 53, 56);

    private static readonly Rectangle NoviceEmblemRegion = new(1750, 690, 145, 100);
    private static readonly Rectangle NoviceFirstStar = new(1733, 912, 13, 13);
    private static readonly Rectangle NoviceSecondStar = new(1667, 870, 13, 13);
    private static readonly Rectangle NoviceThirdStar = new(1601, 773, 13, 13);
    private static readonly RankDefinition NoviceOne = new("初心1", 20);
    private static readonly RankDefinition NoviceTwo = new("初心2", 80);
    private readonly Rgb24[] noviceEmblem;

    private readonly string tesseractPath;
    private readonly bool[] titleTemplate;
    private readonly Rgb24[] confirmTemplate;
    private readonly Rgb24[] leftStarTemplate;
    private readonly BadgeTemplate[] badges;

    public static Rectangle DefaultPointRegion => new(2128, 724, 242, 43);

    public ResultRecognizer(string tesseractPath, string templateDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tesseractPath);
        this.tesseractPath = tesseractPath;

        BadgeTemplate fourPlayerBadge;
        using (var fourPlayers = Image.Load<Rgb24>(Path.Combine(templateDirectory, "4players.png")))
        {
            using var title = new Patch(fourPlayers, TitleRegion, FrameGeometry.Template);
            titleTemplate = new bool[TitleRegion.Width * TitleRegion.Height];
            for (int y = 0; y < TitleRegion.Height; y++)
            {
                var row = title.GetRow(y);
                for (int x = 0; x < row.Length; x++)
                    titleTemplate[y * row.Length + x] = IsTitleStroke(row[x]);
            }

            confirmTemplate = LoadTemplate(fourPlayers, ConfirmRegion);
            leftStarTemplate = LoadTemplate(fourPlayers, LeftStarRegion);
            fourPlayerBadge = new("雀傑1", 1200, LoadTemplate(fourPlayers, BadgeRegion));
        }

        using var threePlayers = Image.Load<Rgb24>(Path.Combine(templateDirectory, "3players.png"));
        badges = [fourPlayerBadge, new("雀傑2", 1400, LoadTemplate(threePlayers, BadgeRegion))];
        using var novice = Image.Load<Rgb24>(Path.Combine(templateDirectory, "novice-emblem.png"));
        noviceEmblem = LoadTemplate(novice, novice.Bounds);
    }

    public async Task<FrameReading> ReadAsync(
        Image<Rgb24> frame,
        Rectangle? pointRegion = null,
        CancellationToken cancellationToken = default) =>
        (await ReadWithGeometryAsync(frame, FrameGeometry.Detect(frame), pointRegion, cancellationToken).ConfigureAwait(false)).Reading;

    public async Task<(FrameReading Reading, FrameGeometry Geometry)> ReadWithGeometryAsync(
        Image<Rgb24> frame,
        FrameGeometry geometry,
        Rectangle? pointRegion = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsResultScreen(frame, geometry))
        {
            var aligned = AlignToTitle(frame, geometry);
            if (aligned is null || !IsResultScreen(frame, aligned.Value))
                return (default, geometry);
            geometry = aligned.Value;
        }

        var region = pointRegion ?? DefaultPointRegion;
        if (region.Width <= 0 || region.Height <= 0 || !FrameGeometry.ReferenceViewport.Contains(region) ||
            !geometry.Reference.Contains(region))
            return (new(true, null), geometry);

        var badge = ReadBadge(frame, geometry);
        if (badge is null)
            return (new(true, null), geometry);

        using var line = PreparePointLine(frame, region, geometry);
        if (line is null)
            return (new(true, null), geometry);

        var text = await ReadTextAsync(line, "7", cancellationToken).ConfigureAwait(false);
        var result = ParseResult(text.AsSpan().Trim(), badge);
        if (result is null)
        {
            text = await ReadTextAsync(line, "8", cancellationToken).ConfigureAwait(false);
            result = ParseResult(text.AsSpan().Trim(), badge);
        }
        return (new(true, result), geometry);
    }

    private bool IsResultScreen(Image<Rgb24> frame, FrameGeometry geometry)
    {
        var limit = (int)(titleTemplate.Length * TitleError * TitleError);
        if (!geometry.Reference.Contains(TitleRegion) || !geometry.Reference.Contains(ConfirmRegion))
            return false;

        using var title = new Patch(frame, TitleRegion, geometry);
        return TitleMismatches(title, 0, 0, 1, limit) <= limit &&
            ColorError(frame, ConfirmRegion, geometry, confirmTemplate) <= ConfirmError;
    }

    private FrameGeometry? AlignToTitle(Image<Rgb24> frame, FrameGeometry geometry)
    {
        // Search a bounded neighborhood in reference coordinates. Read the patch once and
        // sample sparsely until a likely position is found; confirm it at full resolution.
        const int searchStep = 2;
        const int sampleStep = 4;
        var neighborhood = TitleRegion;
        neighborhood.Inflate(FrameGeometry.ReferenceViewport.Width / 12, FrameGeometry.ReferenceViewport.Height / 12);
        var search = Rectangle.Intersect(neighborhood, geometry.Reference);
        var maxX = search.Width - TitleRegion.Width;
        var maxY = search.Height - TitleRegion.Height;
        if (maxX < 0 || maxY < 0)
            return null;

        using var patch = new Patch(frame, search, geometry);
        var best = new Point(0, 0);
        int bestError = int.MaxValue;
        for (int y = 0; y <= maxY; y += searchStep)
        {
            for (int x = 0; x <= maxX; x += searchStep)
            {
                int error = TitleMismatches(patch, x, y, sampleStep, bestError - 1);
                if (error >= bestError) continue;
                best = new Point(x, y);
                bestError = error;
            }
        }

        // Allow for sub-grid misalignment in the coarse pass.
        var sampledPixels = ((TitleRegion.Width + sampleStep - 1) / sampleStep) *
            ((TitleRegion.Height + sampleStep - 1) / sampleStep);
        if (bestError > sampledPixels * 2 * TitleError * TitleError)
            return null;

        var candidate = best;
        var limit = (int)(titleTemplate.Length * TitleError * TitleError);
        bestError = limit + 1;
        for (int y = Math.Max(0, candidate.Y - searchStep + 1); y <= Math.Min(maxY, candidate.Y + searchStep - 1); y++)
        {
            for (int x = Math.Max(0, candidate.X - searchStep + 1); x <= Math.Min(maxX, candidate.X + searchStep - 1); x++)
            {
                int error = TitleMismatches(patch, x, y, 1, bestError - 1);
                if (error >= bestError) continue;
                best = new Point(x, y);
                bestError = error;
            }
        }

        var offset = new Point(search.X + best.X - TitleRegion.X, search.Y + best.Y - TitleRegion.Y);
        return bestError <= limit && offset != Point.Empty ? geometry.OffsetBy(offset) : null;
    }

    private int TitleMismatches(Patch patch, int left, int top, int step, int limit)
    {
        int mismatches = 0;
        for (int y = 0; y < TitleRegion.Height; y += step)
        {
            var row = patch.GetRow(top + y).Slice(left, TitleRegion.Width);
            var expected = titleTemplate.AsSpan(y * TitleRegion.Width, TitleRegion.Width);
            for (int x = 0; x < row.Length; x += step)
            {
                if (IsTitleStroke(row[x]) != expected[x] && ++mismatches > limit)
                    return mismatches;
            }
        }
        return mismatches;
    }

    private RankDefinition? ReadBadge(Image<Rgb24> frame, FrameGeometry geometry)
    {
        if (ColorError(frame, NoviceEmblemRegion, geometry, noviceEmblem) <= BadgeError)
        {
            if (!IsLitStar(frame, NoviceFirstStar, geometry) || IsLitStar(frame, NoviceThirdStar, geometry))
                return null;
            return IsLitStar(frame, NoviceSecondStar, geometry) ? NoviceTwo : NoviceOne;
        }

        if (ColorError(frame, LeftStarRegion, geometry, leftStarTemplate) > BadgeError)
            return null;

        using var patch = new Patch(frame, BadgeRegion, geometry);
        BadgeTemplate? best = null;
        double bestError = double.PositiveInfinity;
        double nextError = double.PositiveInfinity;
        foreach (var badge in badges)
        {
            double error = ColorError(patch, badge.Pixels, BadgeRegion.Height);
            if (error < bestError)
            {
                nextError = bestError;
                bestError = error;
                best = badge;
            }
            else if (error < nextError)
            {
                nextError = error;
            }
        }

        return bestError <= BadgeError && nextError - bestError >= BadgeMargin ? best : null;
    }

    private static bool IsLitStar(Image<Rgb24> frame, Rectangle region, FrameGeometry geometry)
    {
        using var patch = new Patch(frame, region, geometry);
        int lit = 0;
        for (int y = 0; y < region.Height; y++)
        foreach (var pixel in patch.GetRow(y))
            if (pixel.R >= 170 && pixel.G >= 100 && pixel.R - pixel.B >= 65) lit++;
        return lit > region.Width * region.Height / 2;
    }

    private static bool IsTitleStroke(Rgb24 pixel) => pixel.R >= 184 && pixel.G >= 184 && pixel.B >= 184;

    private static Rgb24[] LoadTemplate(Image<Rgb24> image, Rectangle region)
    {
        using var patch = new Patch(image, region, FrameGeometry.Template);
        var template = new Rgb24[region.Width * region.Height];
        for (int y = 0; y < region.Height; y++)
            patch.GetRow(y).CopyTo(template.AsSpan(y * region.Width, region.Width));
        return template;
    }

    private static double ColorError(Image<Rgb24> frame, Rectangle region, FrameGeometry geometry, Rgb24[] template)
    {
        using var patch = new Patch(frame, region, geometry);
        return ColorError(patch, template, region.Height);
    }

    private static double ColorError(Patch patch, Rgb24[] template, int height)
    {
        long sum = 0;
        for (int y = 0; y < height; y++)
        {
            var row = patch.GetRow(y);
            var expected = template.AsSpan(y * row.Length, row.Length);
            for (int x = 0; x < row.Length; x++)
            {
                var a = row[x];
                var b = expected[x];
                int red = a.R - b.R, green = a.G - b.G, blue = a.B - b.B;
                sum += red * red + green * green + blue * blue;
            }
        }
        return Math.Sqrt(sum / (3.0 * 255 * 255 * template.Length));
    }

    private static Image<L8>? PreparePointLine(Image<Rgb24> frame, Rectangle region, FrameGeometry geometry)
    {
        using var patch = new Patch(frame, region, geometry);
        using var mask = new Image<L8>(region.Width + 2 * OcrBorder, region.Height + 2 * OcrBorder, new L8(255));
        bool hasInk = false;
        for (int y = 0; y < region.Height; y++)
        {
            var colors = patch.GetRow(y);
            var pixels = mask.DangerousGetPixelRowMemory(y + OcrBorder).Span.Slice(OcrBorder, region.Width);
            for (int x = 0; x < colors.Length; x++)
            {
                var p = colors[x];
                if (p.G > 128 && p.B > 128 && p.G - p.R >= 48 && p.B - p.R >= 48)
                {
                    pixels[x] = default;
                    hasInk = true;
                }
            }
        }

        return hasInk
            ? mask.Clone(context => context.Resize(mask.Width * 2, mask.Height * 2, KnownResamplers.MitchellNetravali))
            : null;
    }

    private async Task<string> ReadTextAsync(Image<L8> line, string pageSegmentationMode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(tesseractPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "stdin", "stdout", "-l", "eng", "--psm", pageSegmentationMode, "-c", "tessedit_char_whitelist=0123456789/" }
        };

        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                using var input = process.StandardInput.BaseStream;
                await line.SaveAsPngAsync(input, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (process.HasExited && process.ExitCode != 0)
            {
                // The OCR process can exit before finishing its input (for example, a missing language pack).
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Tesseract exited with code {process.ExitCode}: {(await error.ConfigureAwait(false)).Trim()}");

            return await output.ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
    }

    private static RankResult? ParseResult(ReadOnlySpan<char> text, RankDefinition badge)
    {
        int slash = text.IndexOf('/');
        if (slash < 0 ||
            !int.TryParse(text[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out int points) ||
            !int.TryParse(text[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int limit) ||
            limit != badge.Limit || points >= limit)
        {
            return null;
        }

        return new(badge.Rank, points, limit);
    }

    private record RankDefinition(string Rank, int Limit);
    private sealed record BadgeTemplate(string Rank, int Limit, Rgb24[] Pixels) : RankDefinition(Rank, Limit);

    private readonly struct Patch : IDisposable
    {
        private readonly Image<Rgb24> image;
        private readonly Rectangle region;
        private readonly bool resized;

        public Patch(Image<Rgb24> frame, Rectangle region, FrameGeometry geometry)
        {
            var reference = geometry.Reference;
            var viewport = geometry.Viewport;
            var x = region.X - reference.X;
            var y = region.Y - reference.Y;
            resized = viewport.Size != reference.Size;
            if (resized)
            {
                // Resample just the patch, using the game viewport rather than the whole window.
                var resize = new ResizeProcessor(new ResizeOptions
                {
                    Size = region.Size,
                    Mode = ResizeMode.Manual,
                    TargetRectangle = new(-x, -y, reference.Width, reference.Height),
                    Sampler = KnownResamplers.Lanczos3
                }, viewport.Size);
                image = frame.Clone(context => context.ApplyProcessor(resize, viewport));
                this.region = image.Bounds;
            }
            else
            {
                image = frame;
                this.region = new(viewport.X + x, viewport.Y + y, region.Width, region.Height);
            }
        }

        public ReadOnlySpan<Rgb24> GetRow(int y) =>
            image.DangerousGetPixelRowMemory(region.Y + y).Span.Slice(region.X, region.Width);

        public void Dispose()
        {
            if (resized)
                image.Dispose();
        }
    }
}
