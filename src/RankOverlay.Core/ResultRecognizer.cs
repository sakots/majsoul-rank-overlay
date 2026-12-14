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

    private readonly string tesseractPath;
    private readonly bool[] titleTemplate;
    private readonly Rgb24[] confirmTemplate;
    private readonly Rgb24[] leftStarTemplate;
    private readonly BadgeTemplate[] badges;

    public static Rectangle DefaultPointRegion => new(2140, 724, 218, 43);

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
    }

    public Task<FrameReading> ReadAsync(
        Image<Rgb24> frame,
        Rectangle? pointRegion = null,
        CancellationToken cancellationToken = default) =>
        ReadAsync(frame, FrameGeometry.Detect(frame), pointRegion, cancellationToken);

    public async Task<FrameReading> ReadAsync(
        Image<Rgb24> frame,
        FrameGeometry geometry,
        Rectangle? pointRegion = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsResultScreen(frame, geometry))
            return default;

        var region = pointRegion ?? DefaultPointRegion;
        if (region.Width <= 0 || region.Height <= 0 || !FrameGeometry.ReferenceViewport.Contains(region))
            return new(true, null);

        var badge = ReadBadge(frame, geometry);
        if (badge is null)
            return new(true, null);

        using var line = PreparePointLine(frame, region, geometry);
        if (line is null)
            return new(true, null);

        var text = await ReadTextAsync(line, cancellationToken).ConfigureAwait(false);
        return new(true, ParseResult(text.AsSpan().Trim(), badge));
    }

    private bool IsResultScreen(Image<Rgb24> frame, FrameGeometry geometry)
    {
        using var title = new Patch(frame, TitleRegion, geometry);
        int mismatches = 0;
        for (int y = 0; y < TitleRegion.Height; y++)
        {
            var row = title.GetRow(y);
            for (int x = 0; x < row.Length; x++)
            {
                if (IsTitleStroke(row[x]) != titleTemplate[y * row.Length + x])
                    mismatches++;
            }
        }

        return mismatches <= titleTemplate.Length * TitleError * TitleError &&
            ColorError(frame, ConfirmRegion, geometry, confirmTemplate) <= ConfirmError;
    }

    private BadgeTemplate? ReadBadge(Image<Rgb24> frame, FrameGeometry geometry)
    {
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
                if (p.G > 153 && p.B > 153 && p.G - p.R >= 59 && p.B - p.R >= 59)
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

    private async Task<string> ReadTextAsync(Image<L8> line, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(tesseractPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "stdin", "stdout", "-l", "eng", "--psm", "7", "-c", "tessedit_char_whitelist=0123456789/" }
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

    private static RankResult? ParseResult(ReadOnlySpan<char> text, BadgeTemplate badge)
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

    private sealed record BadgeTemplate(string Rank, int Limit, Rgb24[] Pixels);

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
