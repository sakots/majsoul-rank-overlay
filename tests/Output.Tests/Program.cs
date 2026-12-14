using System.Text;
using RankOverlay;

var folder = Directory.CreateTempSubdirectory();
try { Run(folder.FullName); }
finally { folder.Delete(recursive: true); }

static void Run(string directory)
{
var path = Path.Combine(directory, "rank.txt");
var writer = new OverlayWriter(path);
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
Expect("雀傑1 673/1200");
var marker = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
File.SetLastWriteTimeUtc(path, marker);
Observe(original, 5);
Observe(original, 6);
if (File.GetLastWriteTimeUtc(path) != marker) throw new Exception("Duplicate was saved again");
writer.Correct("雀傑1 674/1200");
Observe(null, 7);
Observe(unrecognized, 8);
Observe(original, 9);
Observe(original, 10);
Expect("雀傑1 674/1200");
Observe(playing, 11);
Observe(original, 12);
Observe(promoted, 13);
Expect("雀傑1 674/1200");
Observe(promoted, 14);
Expect("雀傑2 700/1400");
Observe(playing, 15);
Observe(original, 16);
Observe(original, 17);
Expect("雀傑1 673/1200");
Console.WriteLine("Output regression cases passed");
}
