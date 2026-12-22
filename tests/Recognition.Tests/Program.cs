using RankOverlay;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

string images = Path.Combine(AppContext.BaseDirectory, "images");
string templates = Path.Combine(images, "templates");
var recognizer = new ResultRecognizer(Environment.GetEnvironmentVariable("TESSERACT_PATH") ?? "tesseract", templates);
const string fourResultCapture = "captures/4players/result/result-expert-1-673";
const string threeResultCapture = "captures/3players/result/result-expert-2-238";
const string friendlyCapture = "captures/4players/in-play-friendly";

await ExpectScreenshot("templates/result-screen", new("雀傑1", 732, 1200), [100]);
await ExpectScreenshot("captures/3players/result/result-expert-2-310", new("雀傑2", 310, 1400), [100]);
await ExpectScreenshot(fourResultCapture, new("雀傑1", 673, 1200), [50, 75, 100, 125, 150]);
await ExpectScreenshot(threeResultCapture, new("雀傑2", 238, 1400), [50, 75, 100, 125, 150]);
await ExpectScreenshot("captures/4players/result/result-adept-2-774", new("雀士2", 774, 800), [75, 100]);
await ExpectScreenshot("captures/4players/result/result-adept-3-500", new("雀士3", 500, 1000), [75, 100]);

var withoutOcr = new ResultRecognizer(Path.Combine(AppContext.BaseDirectory, "missing-tesseract"), templates);
using var game = Load(friendlyCapture);
Expect("active match", default, await withoutOcr.ReadAsync(game));

using var four = Load(fourResultCapture);
using var three = Load(threeResultCapture);
Rectangle points = ResultRecognizer.DefaultPointRegion;
var content = new Rectangle(0, 45, 2563, 1439);
var fourResult = new FrameReading(true, new RankResult("雀傑1", 673, 1200));
var threeResult = new FrameReading(true, new RankResult("雀傑2", 238, 1400));

using (var misreadSeparator = four.Clone())
using (var pointPatch = Load("fixtures/points-544-of-1200"))
{
    Copy(pointPatch, pointPatch.Bounds, misreadSeparator, points.Location);
    Expect("slash misread as a digit in line mode", new(true, new("雀傑1", 544, 1200)), await recognizer.ReadAsync(misreadSeparator));
}

using (var extraDigit = four.Clone())
using (var pointPatch = Load("fixtures/points-595-of-1200"))
{
    Copy(pointPatch, pointPatch.Bounds, extraDigit, points.Location);
    Expect("extra digit yields points above rank limit in line mode", new(true, new("雀傑1", 595, 1200)), await recognizer.ReadAsync(extraDigit));
}

// Compose four-digit lines using glyphs from the game rather than a system font.
using (var fourDigits = four.Clone())
{
    Fill(fourDigits, new Rectangle(2128, 724, 242, 43), default);
    Copy(four, new Rectangle(2252, 724, 15, 43), fourDigits, new Point(2132, 724)); // 1
    Copy(four, new Rectangle(2297, 724, 25, 43), fourDigits, new Point(2147, 724)); // 0
    Copy(four, new Rectangle(2172, 724, 175, 43), fourDigits, new Point(2184, 724)); // 73/1200
    Expect("four-player four-digit points", new(true, new("雀傑1", 1073, 1200)), await recognizer.ReadAsync(fourDigits));
}

using (var fourDigits = three.Clone())
{
    Fill(fourDigits, new Rectangle(2128, 724, 242, 43), default);
    Copy(three, new Rectangle(2252, 724, 15, 43), fourDigits, new Point(2132, 724)); // 1
    Copy(three, new Rectangle(2147, 724, 200, 43), fourDigits, new Point(2160, 724)); // 238/1400
    Expect("three-player four-digit points", new(true, new("雀傑2", 1238, 1400)), await recognizer.ReadAsync(fourDigits));
    Resize(fourDigits, 75);
    Expect("scaled three-player four-digit points", new(true, new("雀傑2", 1238, 1400)), await recognizer.ReadAsync(fourDigits));
}

using (var windowWithBorder = three.Clone())
{
    Fill(windowWithBorder, new Rectangle(0, 0, windowWithBorder.Width, 2), new Rgb24(47, 47, 47));
    Expect("Windows capture with a dark border above the title bar", threeResult, await recognizer.ReadAsync(windowWithBorder));
}

using (var offset = OffsetWithinCapture(four))
{
    var (reading, geometry) = await recognizer.ReadWithGeometryAsync(offset, FrameGeometry.Detect(offset));
    Expect("result offset inside the captured window", fourResult, reading);
    GeometryCheck(geometry, points, new RectangleF(2165, 753, 242, 43));
}

using (var offset = OffsetWithinCapture(three))
{
    Expect("three-player result offset inside the captured window", threeResult, await recognizer.ReadAsync(offset));
    Resize(offset, 75);
    Expect("scaled three-player result offset inside the captured window", threeResult, await recognizer.ReadAsync(offset));
}

using (var fullscreen = four.Clone(context => context.Crop(content)))
    Expect("borderless 16:9 game", fourResult, await recognizer.ReadAsync(fullscreen));

using (var wide = WithWindowPadding(three, content, 1600, 898, 211, 0, 72, 0, new Rgb24(28, 28, 28)))
{
    Expect("wide window with pillarboxing and dark title bar", threeResult, await recognizer.ReadAsync(wide));
    GeometryCheck(FrameGeometry.Detect(wide), points, new RectangleF(1539.4f, 495.7f, 151.1f, 26.8f));
}

using (var tall = WithWindowPadding(four, content, 1280, 719, 0, 95, 28, 109, new Rgb24(241, 243, 249)))
    Expect("tall window with letterboxing and a different title bar", fourResult, await recognizer.ReadAsync(tall));

using (var paddedGame = WithWindowPadding(game, content, 1600, 898, 211, 0, 72, 0, new Rgb24(28, 28, 28)))
    Expect("padded active match", default, await withoutOcr.ReadAsync(paddedGame));

using (var noTitle = four.Clone())
{
    Fill(noTitle, new Rectangle(1200, 125, 146, 80), default);
    Expect("result without title", default, await withoutOcr.ReadAsync(noTitle));
    using var offset = OffsetWithinCapture(noTitle);
    Expect("offset confirm button alone does not identify a result", default, await withoutOcr.ReadAsync(offset));
}

using (var wideWithoutConfirm = Load("captures/3players/result/result-saint-3-4500"))
{
    Fill(wideWithoutConfirm, new Rectangle(1595, 826, 230, 85), default);
    Expect("ultrawide result without confirm button", default, await withoutOcr.ReadAsync(wideWithoutConfirm));
}

using (var noConfirm = four.Clone())
{
    Fill(noConfirm, new Rectangle(2180, 1320, 315, 90), default);
    Expect("result without confirm button", default, await withoutOcr.ReadAsync(noConfirm));
}

using (var unknownBadge = four.Clone())
{
    Fill(unknownBadge, new Rectangle(1670, 594, 320, 355), default);
    Expect("result without known badge", new(true, null), await withoutOcr.ReadAsync(unknownBadge));
}

using (var extraStar = three.Clone())
{
    Fill(extraStar, new Rectangle(1588, 749, 53, 56), new Rgb24(246, 182, 94));
    Expect("three lit stars with a two-star point limit", new(true, null), await recognizer.ReadAsync(extraStar));
}

using (var mismatchedLimit = four.Clone())
{
    Copy(three, points, mismatchedLimit, points.Location);
    Expect("four-player badge with three-player point limit", new(true, null), await recognizer.ReadAsync(mismatchedLimit));
}

using (var unreadable = four.Clone())
{
    Fill(unreadable, points, default);
    Expect("missing point line", new(true, null), await withoutOcr.ReadAsync(unreadable));
}

using (var moved = four.Clone())
{
    Rectangle custom = new(points.X + 24, points.Y + 48, points.Width, points.Height);
    Fill(moved, points, default);
    Copy(four, points, moved, custom.Location);
    Resize(moved, 75);
    Expect("custom point region, default area no longer works", new(true, null), await recognizer.ReadAsync(moved));
    Expect("custom point region at 75% scale", new(true, new("雀傑1", 673, 1200)), await recognizer.ReadAsync(moved, custom));
}

var modeRecognizer = new MatchModeRecognizer(templates);
foreach (var (name, threePlayer) in new[]
{
    ("captures/3players/in-play/east-1", true),
    ("captures/3players/in-play/east-1a", true),
    ("captures/3players/in-play/east-1b", true),
    ("captures/4players/in-play/east-1", false),
    ("captures/4players/in-play/east-3", false),
    (friendlyCapture, false)
})
{
    using var baseline = Load(name);
    ExpectMode(name, threePlayer, baseline);
    foreach (int scale in new[] { 50, 75, 125 })
    {
        using var resized = baseline.Clone(context => ApplyScale(context, baseline.Size, scale));
        ExpectMode($"{name} at {scale}%", threePlayer, resized);
    }
}

ExpectMode("mode hidden on three-player result", null, three, resultScreen: true);
ExpectMode("mode hidden on four-player result", null, four, resultScreen: true);
using (var dimmedResult = Load("captures/3players/result/result-adept-2-327"))
{
    ExpectMode("visible three-player label on result", true, dimmedResult, resultScreen: true);
    Expect("visible-label result rank and points", new(true, new("雀士2", 327, 800)), await recognizer.ReadAsync(dimmedResult));
}

await ExpectFourPlayerUpdate();
await ExpectBadgeFallback();
await ExpectThreePlayerUpdateThroughAnimation();

async Task ExpectBadgeFallback()
{
    var folder = Directory.CreateTempSubdirectory();
    try
    {
        foreach (var (name, threePlayer, text) in new[]
        {
            ("captures/3players/result/result-saint-3-4500", true, "三麻 雀聖3 4500/9000"),
            ("captures/3players/result/result-expert-2-286", true, "三麻 雀傑2 286/1400"),
            ("templates/result-screen", false, "四麻 雀傑1 732/1200"),
            ("captures/3players/result/result-adept-2-327", true, "三麻 雀士2 327/800"),
            ("captures/4players/result/result-adept-2-774", false, "四麻 雀士2 774/800")
        })
        {
            using var frame = Load(name);
            var (reading, geometry) = await recognizer.ReadWithGeometryAsync(frame, FrameGeometry.Detect(frame));
            string threePath = Path.Combine(folder.FullName, Path.GetFileName(name) + "-3.txt");
            string fourPath = Path.Combine(folder.FullName, Path.GetFileName(name) + "-4.txt");
            var output = new MatchOutput(threePath, fourPath, null);
            var badgeMode = recognizer.ReadBadgeMode(frame, geometry, reading.Result!);
            output.Observe(reading, TimeSpan.Zero, badgeThreePlayer: badgeMode);
            output.Observe(reading, TimeSpan.FromSeconds(1), badgeThreePlayer: badgeMode);
            if (File.ReadAllText(threePlayer ? threePath : fourPath) != text || File.Exists(threePlayer ? fourPath : threePath))
                throw new InvalidOperationException($"{name}: the badge must update only its mode's file.");

            Fill(frame, Rectangle.Ceiling(geometry.ToFrame(new Rectangle(1671, 588, 323, 320))), default);
            if (recognizer.ReadBadgeMode(frame, geometry, reading.Result!) is not null)
                throw new InvalidOperationException($"{name}: missing badge must not imply a mode.");
        }
    }
    finally { folder.Delete(recursive: true); }
}
async Task ExpectThreePlayerUpdateThroughAnimation()
{
    using var inPlay = Load("captures/3players/in-play/east-1b");
    using var resultScreen = Load("captures/3players/result/result-expert-2-286");
    var inPlayMode = ExpectMode("three-player match before result", true, inPlay);
    var resultMode = ExpectMode("three-player label hidden by the result animation", null, resultScreen, resultScreen: true);
    var playing = await withoutOcr.ReadAsync(inPlay);
    Expect("in-play frame isn't a result", default, playing);
    var result = await recognizer.ReadAsync(resultScreen);
    Expect("updated three-player points, not the delta", new(true, new("雀傑2", 286, 1400)), result);

    var directory = Directory.CreateTempSubdirectory();
    try
    {
        string threePath = Path.Combine(directory.FullName, "rank-3.txt");
        string fourPath = Path.Combine(directory.FullName, "rank-4.txt");
        const string previousFour = "四麻 雀傑1 503/1200";
        File.WriteAllText(fourPath, previousFour);
        var output = new MatchOutput(threePath, fourPath, null);
        output.Observe(playing, TimeSpan.Zero, inPlayMode);
        output.Observe(result, TimeSpan.FromSeconds(40), resultMode);
        output.Observe(playing, TimeSpan.FromSeconds(41));
        output.Observe(result, TimeSpan.FromSeconds(42), resultMode);
        if (File.Exists(threePath))
            throw new InvalidOperationException("A missed result frame must restart point confirmation.");
        output.Observe(result, TimeSpan.FromSeconds(43), resultMode);
        if (File.ReadAllText(threePath) != "三麻 雀傑2 286/1400" || File.ReadAllText(fourPath) != previousFour)
            throw new InvalidOperationException("The three-player result should update only rank-3.txt despite the hidden label.");
    }
    finally { directory.Delete(recursive: true); }
}

async Task ExpectFourPlayerUpdate()
{
    using var inPlay = Load("captures/4players/in-play/east-1a-ok");
    using var resultScreen = Load("captures/4players/result/result-expert-1-503");
    var inPlayMode = ExpectMode("four-player match before result", false, inPlay);
    var resultMode = ExpectMode("four-player label during result animation", false, resultScreen, resultScreen: true);
    var playing = await withoutOcr.ReadAsync(inPlay);
    Expect("in-play frame isn't a result", default, playing);
    var result = await recognizer.ReadAsync(resultScreen);
    Expect("updated four-player points, not the delta", new(true, new("雀傑1", 503, 1200)), result);

    var directory = Directory.CreateTempSubdirectory();
    try
    {
        string threePath = Path.Combine(directory.FullName, "rank-3.txt");
        string fourPath = Path.Combine(directory.FullName, "rank-4.txt");
        const string previousThree = "三麻 雀士2 327/800";
        File.WriteAllText(threePath, previousThree);
        File.WriteAllText(fourPath, "四麻 雀傑1 511/1200");
        var output = new MatchOutput(threePath, fourPath, null);
        output.Observe(playing, TimeSpan.Zero, inPlayMode);
        output.Observe(result, TimeSpan.FromSeconds(1), resultMode);
        output.Observe(result, TimeSpan.FromSeconds(2), resultMode);

        if (File.ReadAllText(fourPath) != "四麻 雀傑1 503/1200" || File.ReadAllText(threePath) != previousThree)
            throw new InvalidOperationException("The four-player result should update only rank-4.txt.");
    }
    finally { directory.Delete(recursive: true); }
}

bool? ExpectMode(string name, bool? expected, Image<Rgb24> frame, bool resultScreen = false)
{
    var actual = modeRecognizer.ReadThreePlayer(frame, FrameGeometry.Detect(frame), resultScreen);
    if (actual != expected)
        throw new InvalidOperationException($"{name}: expected mode {expected?.ToString() ?? "unknown"}, got {actual?.ToString() ?? "unknown"}");
    return actual;
}

using (var novice = Load("captures/4players/result/result-novice-2-promotion"))
{
    var noviceTwo = new FrameReading(true, new RankResult("初心2", 0, 80));
    Expect("novice promotion with zero points", noviceTwo, await recognizer.ReadAsync(novice));
    using var noviceOnePoints = Load("fixtures/points-9-of-20");
    var (_, noviceGeometry) = await recognizer.ReadWithGeometryAsync(novice, FrameGeometry.Detect(novice));
    using var noviceOne = novice.Clone();
    Fill(noviceOne, Rectangle.Ceiling(noviceGeometry.ToFrame(new Rectangle(1666, 869, 15, 15))), default);
    Copy(noviceOnePoints, noviceOnePoints.Bounds, noviceOne, Rectangle.Round(noviceGeometry.ToFrame(points)).Location);
    Expect("one lit star and novice one points", new(true, new("初心1", 9, 20)), await recognizer.ReadAsync(noviceOne));
    Fill(noviceOne, Rectangle.Ceiling(noviceGeometry.ToFrame(new Rectangle(1732, 911, 15, 15))), default);
    Expect("novice badge without lit stars", new(true, null), await recognizer.ReadAsync(noviceOne));
}

using (var pointLines = Load("fixtures/rank-point-lines"))
{
    var cases = new (string Asset, string Rank, int Stars, int Points, int Limit)[]
    {
        ("novice", "初心", 3, 95, 200),
        ("adept", "雀士", 1, 350, 600), ("adept", "雀士", 2, 607, 800), ("adept", "雀士", 3, 760, 1000),
        ("expert", "雀傑", 3, 1570, 2000),
        ("master", "雀豪", 1, 1800, 2800), ("master", "雀豪", 2, 2180, 3200), ("master", "雀豪", 3, 2750, 3600),
        ("saint", "雀聖", 1, 2880, 4000), ("saint", "雀聖", 2, 5080, 6000), ("saint", "雀聖", 3, 7020, 9000)
    };
    for (int i = 0; i < cases.Length; i++)
    {
        var (asset, rank, stars, pointsRead, limit) = cases[i];
        using var fixture = (stars == 1 ? four : three).Clone();
        var emblemRegion = new Rectangle(1671, 588, 323, 320);
        Fill(fixture, emblemRegion, default);
        using var emblem = Image.Load<Rgba32>(Path.Combine(templates, "rank", "4players", asset + ".png"));
        emblem.Mutate(context => context.Resize(emblemRegion.Size));
        fixture.Mutate(context => context.DrawImage(emblem, emblemRegion.Location, 1f));
        if (stars >= 2)
            Copy(three, new Rectangle(1667, 870, 13, 13), fixture, new Point(1667, 870));
        if (stars == 3)
            Copy(three, new Rectangle(1667, 870, 13, 13), fixture, new Point(1601, 773));
        Copy(pointLines, new Rectangle(0, i * points.Height, points.Width, points.Height), fixture, points.Location);
        Expect($"provisional {rank}{stars}", new(true, new($"{rank}{stars}", pointsRead, limit)), await recognizer.ReadAsync(fixture));
    }
}

Console.WriteLine("Recognition screenshot tests passed.");

async Task ExpectScreenshot(string name, RankResult result, int[] scales)
{
    using var baseline = Load(name);
    foreach (int scale in scales)
    {
        if (scale == 100)
        {
            Expect(name, new(true, result), await recognizer.ReadAsync(baseline));
            continue;
        }

        using var resized = baseline.Clone(context => ApplyScale(context, baseline.Size, scale));
        Expect($"{name} at {scale}%", new(true, result), await recognizer.ReadAsync(resized));
    }
}

Image<Rgb24> Load(string name) => Image.Load<Rgb24>(Path.Combine(images, name + ".png"));

static void Resize(Image<Rgb24> image, int scale) =>
    image.Mutate(context => ApplyScale(context, image.Size, scale));

static void ApplyScale(IImageProcessingContext context, Size size, int scale) =>
    context.Resize((int)Math.Round(size.Width * scale / 100.0), (int)Math.Round(size.Height * scale / 100.0), KnownResamplers.Lanczos3);

static Image<Rgb24> OffsetWithinCapture(Image<Rgb24> source)
{
    var frame = new Image<Rgb24>(source.Width, source.Height, new Rgb24(8, 15, 24));
    Copy(source, new Rectangle(0, 0, source.Width, 45), frame, Point.Empty);
    Copy(source, new Rectangle(0, 45, source.Width - 37, source.Height - 74), frame, new Point(37, 74));
    return frame;
}

static Image<Rgb24> WithWindowPadding(Image<Rgb24> source, Rectangle content, int width, int height, int side, int top, int title, int bottom, Rgb24 titleColor)
{
    using var resized = source.Clone(context => context.Crop(content).Resize(width, height, KnownResamplers.Lanczos3));
    var frame = new Image<Rgb24>(width + 2 * side, title + top + height + bottom);
    Fill(frame, new Rectangle(0, 0, frame.Width, title), titleColor);
    Copy(resized, resized.Bounds, frame, new Point(side, title + top));
    return frame;
}

static void GeometryCheck(FrameGeometry geometry, Rectangle region, RectangleF expected)
{
    var position = geometry.ToFrame(region);
    if (Math.Abs(position.X - expected.X) > 1 || Math.Abs(position.Y - expected.Y) > 1 ||
        Math.Abs(position.Width - expected.Width) > 1 || Math.Abs(position.Height - expected.Height) > 1)
        throw new InvalidOperationException($"Point overlay: expected near {expected}, got {position}");
}

static void Fill(Image<Rgb24> image, Rectangle region, Rgb24 color) =>
    image.ProcessPixelRows(rows =>
    {
        for (int y = region.Top; y < region.Bottom; y++)
            rows.GetRowSpan(y).Slice(region.Left, region.Width).Fill(color);
    });

static void Copy(Image<Rgb24> source, Rectangle region, Image<Rgb24> destination, Point location) =>
    source.ProcessPixelRows(destination, (sourceRows, destinationRows) =>
    {
        for (int y = 0; y < region.Height; y++)
            sourceRows.GetRowSpan(region.Y + y).Slice(region.X, region.Width)
                .CopyTo(destinationRows.GetRowSpan(location.Y + y).Slice(location.X, region.Width));
    });

static void Expect(string name, FrameReading expected, FrameReading actual)
{
    if (actual != expected)
        throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
}
