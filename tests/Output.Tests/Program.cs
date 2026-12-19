using System.Text;
using RankOverlay;

var folder = Directory.CreateTempSubdirectory();
try { Run(folder.FullName); }
finally { folder.Delete(recursive: true); }

static void Run(string directory)
{
var path = Path.Combine(directory, "rank.txt");
var writer = new MatchOutput(Path.Combine(directory, "unused-three.txt"), path, false);
var original = new FrameReading(true, new RankResult("雀傑1", 673, 1200));
var promoted = new FrameReading(true, new RankResult("雀傑2", 700, 1400));
var unrecognized = new FrameReading(true, null);
var playing = new FrameReading(false, null);

void Observe(FrameReading? reading, int seconds) => writer.Observe(reading, TimeSpan.FromSeconds(seconds));
void Expect(string value)
{
    if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(value)))
        throw new Exception($"Expected one UTF-8 line: {value}");
}

Observe(original, 1);
Observe(unrecognized, 2);
Observe(original, 3);
if (File.Exists(path)) throw new Exception("Unstable result was saved");
Observe(original, 4);
Expect("四麻 雀傑1 673/1200");
var marker = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
File.SetLastWriteTimeUtc(path, marker);
Observe(original, 5);
Observe(original, 6);
if (File.GetLastWriteTimeUtc(path) != marker) throw new Exception("Duplicate was saved again");
writer.Correct("雀傑1 674/1200", false);
Observe(null, 7);
Observe(unrecognized, 8);
Observe(original, 9);
Observe(original, 10);
Expect("四麻 雀傑1 674/1200");
Observe(playing, 11);
Observe(original, 12);
Observe(original, 13);
Expect("四麻 雀傑1 674/1200");
Observe(playing, 14);
Observe(playing, 15);
Observe(original, 16);
Observe(promoted, 17);
Expect("四麻 雀傑1 674/1200");
Observe(promoted, 18);
Expect("四麻 雀傑2 700/1400");
Observe(playing, 19);
Observe(playing, 20);
Observe(original, 21);
Observe(original, 22);
Expect("四麻 雀傑1 673/1200");
var four = Path.Combine(directory, "four-player", "overlay.txt");
var three = Path.Combine(directory, "three-player", "points.txt");
var separate = new MatchOutput(three, four, false);
File.WriteAllText(path, "旧表示");
separate.Observe(original, TimeSpan.FromSeconds(18));
separate.Observe(original, TimeSpan.FromSeconds(19));
separate.Configure(three, four, true);
separate.Observe(original, TimeSpan.FromSeconds(20));
separate.Observe(original, TimeSpan.FromSeconds(21));
if (File.Exists(three)) throw new Exception("An open four-player result leaked into three-player output");
separate.Correct("三麻雀傑2 239/1400", true);
separate.Observe(unrecognized, TimeSpan.FromSeconds(22));
separate.Observe(original, TimeSpan.FromSeconds(23));
separate.Observe(original, TimeSpan.FromSeconds(24));
if (File.ReadAllText(three) != "三麻 雀傑2 239/1400") throw new Exception("An unresolved screen cleared the match switch guard");
separate.Observe(playing, TimeSpan.FromSeconds(25));
separate.Observe(playing, TimeSpan.FromSeconds(26));
separate.Observe(promoted, TimeSpan.FromSeconds(27));
separate.Observe(promoted, TimeSpan.FromSeconds(28));
if (File.ReadAllText(four) != "四麻 雀傑1 673/1200" || File.ReadAllText(three) != "三麻 雀傑2 700/1400" || File.ReadAllText(path) != "旧表示")
    throw new Exception("Match outputs or the old shared file changed unexpectedly");

var auto = new MatchOutput(three, four, null);
void Auto(FrameReading? frame, int seconds, bool? mode = null) => auto.Observe(frame, TimeSpan.FromSeconds(seconds), mode);
void ExpectModes(string fourText, string threeText)
{
    if (File.ReadAllText(four) != $"四麻 {fourText}" || File.ReadAllText(three) != $"三麻 {threeText}")
        throw new Exception("Auto mode changed the wrong match output or failed to save a result.");
}
Auto(promoted, 29);
Auto(promoted, 30);
ExpectModes("雀傑1 673/1200", "雀傑2 700/1400");
Auto(playing, 31);
Auto(playing, 32, true);
Auto(playing, 33);
Auto(original, 34);
Auto(original, 35);
ExpectModes("雀傑1 673/1200", "雀傑1 673/1200");
auto.Correct("雀傑1 674/1200", true);
Auto(original, 36);
ExpectModes("雀傑1 673/1200", "雀傑1 674/1200");
Auto(playing, 37);
Auto(playing, 38);
Auto(promoted, 39);
Auto(promoted, 40);
ExpectModes("雀傑1 673/1200", "雀傑1 674/1200");
Auto(playing, 41, false);
Auto(playing, 42, false);
Auto(unrecognized, 43);
Auto(promoted, 44);
Auto(promoted, 45);
ExpectModes("雀傑2 700/1400", "雀傑1 674/1200");
Auto(playing, 46, true);
Auto(playing, 47, true);
Auto(original, 107);
Auto(original, 108);
ExpectModes("雀傑2 700/1400", "雀傑1 674/1200");
Auto(playing, 109, false);
Auto(playing, 110, false);
auto.ResetCapture(TimeSpan.FromSeconds(111));
Auto(original, 112);
Auto(original, 113);
ExpectModes("雀傑2 700/1400", "雀傑1 674/1200");
Auto(playing, 114, true);
Auto(playing, 115, true);
auto.Observe(original, TimeSpan.FromSeconds(147), detectedThreePlayer: false, badgeThreePlayer: true);
auto.Observe(original, TimeSpan.FromSeconds(148), detectedThreePlayer: false, badgeThreePlayer: true);
ExpectModes("雀傑1 673/1200", "雀傑1 674/1200");
auto.Configure(three, four, true);
auto.TryPublishReadyResult();
Auto(original, 149);
Auto(original, 150);
ExpectModes("雀傑1 673/1200", "雀傑1 674/1200");

foreach (bool threePlayer in new[] { true, false })
{
    var fallbackThree = Path.Combine(directory, $"recovery-{threePlayer}-3.txt");
    var fallbackFour = Path.Combine(directory, $"recovery-{threePlayer}-4.txt");
    var unresolved = new MatchOutput(fallbackThree, fallbackFour, null);
    unresolved.Observe(original, TimeSpan.FromSeconds(1));
    unresolved.Observe(original, TimeSpan.FromSeconds(2));
    if (File.Exists(fallbackThree) || File.Exists(fallbackFour))
        throw new Exception("An unresolved match was saved before picking its mode.");

    unresolved.Configure(fallbackThree, fallbackFour, threePlayer);
    unresolved.TryPublishReadyResult();
    var target = threePlayer ? fallbackThree : fallbackFour;
    var other = threePlayer ? fallbackFour : fallbackThree;
    if (File.ReadAllText(target) != (threePlayer ? "三麻 雀傑1 673/1200" : "四麻 雀傑1 673/1200") || File.Exists(other))
        throw new Exception("Selecting the mode did not immediately save only that mode's result.");

    unresolved.Configure(fallbackThree, fallbackFour, !threePlayer);
    unresolved.TryPublishReadyResult();
    unresolved.Observe(original, TimeSpan.FromSeconds(3));
    unresolved.Observe(original, TimeSpan.FromSeconds(4));
    if (File.Exists(other)) throw new Exception("A published result leaked into the other mode after another switch.");
}

var ambiguousThree = Path.Combine(directory, "ambiguous-3.txt");
var ambiguousFour = Path.Combine(directory, "ambiguous-4.txt");
var ambiguous = new MatchOutput(ambiguousThree, ambiguousFour, null);
ambiguous.Observe(original, TimeSpan.Zero, badgeThreePlayer: true);
ambiguous.Observe(original, TimeSpan.FromSeconds(1), badgeThreePlayer: false);
ambiguous.Observe(original, TimeSpan.FromSeconds(2));
if (File.Exists(ambiguousThree) || File.Exists(ambiguousFour))
    throw new Exception("Conflicting or missing badge evidence must not update either file.");

var delayedPath = Path.Combine(directory, "delayed.txt");
var delayed = new MatchOutput(delayedPath, four, null);
delayed.Observe(original, TimeSpan.FromSeconds(1));
delayed.Observe(original, TimeSpan.FromSeconds(2));
delayed.Observe(null, TimeSpan.FromSeconds(3));
delayed.Configure(delayedPath, four, true);
delayed.TryPublishReadyResult();
delayed.Observe(promoted, TimeSpan.FromSeconds(4));
if (File.Exists(delayedPath)) throw new Exception("A lost or unstable reading was saved after selecting a mode.");
delayed.Observe(promoted, TimeSpan.FromSeconds(5));
if (File.ReadAllText(delayedPath) != "三麻 雀傑2 700/1400")
    throw new Exception("Selecting the mode did not allow the next stable reading to be saved.");

Console.WriteLine("Output regression cases passed");
}
