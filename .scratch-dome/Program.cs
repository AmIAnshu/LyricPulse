using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Styles;
using SkiaSharp;

const float Dt = 1f / 60f;

static (LyricsDocument doc, double[] starts) BuildDoc(int lineCount, double gap, string seedText)
{
    var track = new TitleNormalizer().CreateIdentity("Rap Song", "Tester", "Album", TimeSpan.FromSeconds(lineCount * gap + 12));
    var lines = new List<string>();
    for (var i = 0; i < lineCount; i++)
    {
        var t = 0.5 + (i * gap);
        var whole = (int)Math.Floor(t);
        var hundredths = (int)Math.Round((t - whole) * 100);
        lines.Add($"[00:{whole:00}.{hundredths:00}]{seedText} {i}");
    }
    var lrc = string.Join('\n', lines);
    var doc = new LyricsParser().ParseLrc(track, lrc, LyricsSourceKind.Demo, "Test", isFromCache: false);
    Console.WriteLine($"[doc] lines={doc.Lines.Length} words/line={(doc.Lines.Length > 0 ? doc.Lines[0].Words.Length : 0)} kind={doc.TimingKind}");
    Console.WriteLine($"[doc] first raw lines: {lrc.Split('\n')[0]} | {lrc.Split('\n')[1]}");
    return (doc, doc.Lines.Select(l => l.StartTime.TotalSeconds).ToArray());
}

void Measure(string label, LyricsDocument doc, double width, double height)
{
    using var renderer = new DomeGridStyleRenderer();

    FrameRenderPacket At(double seconds) =>
        FrameRenderPacket.CreateDefault((float)width, (float)height, deltaSeconds: Dt, renderTimeSeconds: seconds) with
        {
            SceneSnapshot = LyricSceneSnapshot.Empty with { Document = doc, EffectivePosition = TimeSpan.FromSeconds(seconds) },
        };

    var first = At(0);
    var em = MathF.Round(StyleLayoutHelper.ResolveStyleFontSize(first, DomeGridStyleRenderer.FontSizeMultiplier) * 0.5f) * 2f;
    var layout = DomeGridLayout.Build(doc.Lines, em, static (text, size) => text.Length * size * 0.58f);

    var hops = new List<float>();
    foreach (var phrase in layout.Phrases)
    {
        for (var i = 1; i < phrase.Words.Length; i++)
        {
            hops.Add(Dist(phrase.Words[i].Center, phrase.Words[i - 1].Center));
        }
    }
    hops.Sort();
    if (hops.Count == 0)
    {
        Console.WriteLine($"{label}: no word hops");
        return;
    }
    var medianHop = hops[hops.Count / 2];

    var start = doc.Lines[0].StartTime.TotalSeconds;
    var stop = doc.Lines[^1].EndTime.TotalSeconds + 8.0;

    var lag = new List<float>();
    var settle = new List<double>();
    var landed = new HashSet<(int, int)>();
    var zoomTrace = new List<string>();
    var lastEnd = doc.Lines[^1].EndTime.TotalSeconds;

    for (var f = 0; f * Dt <= stop; f++)
    {
        var t = f * Dt;
        var slice = ActiveLyricSlice.Resolve(doc, TimeSpan.FromSeconds(t));
        var packet = At(t);
        renderer.Advance(in packet, default);

        var phrase = layout.GetPhrase(slice.ActiveLineIndex);
        var wi = slice.ActiveWordIndex;
        // Lag stats cover the sung part only: the song-end return deliberately travels away from the last word.
        if (t <= lastEnd && phrase is { Words: { Length: > 0 } } p && wi >= 0 && wi < p.Words.Length)
        {
            var word = p.Words[wi];
            var d = Dist(renderer.Camera.Position, word.Center);
            lag.Add(d / medianHop);

            if (!landed.Contains((slice.ActiveLineIndex, wi)))
            {
                var wordStart = slice.CurrentLine!.Words[wi].StartTime.TotalSeconds;
                if (d <= medianHop * 0.6f || t >= wordStart + 3.0)
                {
                    landed.Add((slice.ActiveLineIndex, wi));
                    settle.Add(t - wordStart);
                }
            }
        }

        if (t >= lastEnd - 0.4 && t <= lastEnd + 4.0 && f % 12 == 0)
        {
            var c = renderer.Camera;
            var screenSpeed = c.ScreenVelocityDip.Length;
            var dist = Dist(c.Position, c.TargetPosition);
            zoomTrace.Add(
                $"  t={t,6:F2} tgtZoom={c.TargetZoom,5:F3} zoom={c.Zoom,5:F3} eff={c.EffectiveZoom((float)width, (float)height),5:F3} " +
                $"closing={(c.IsClosingReturn ? "Y" : "n")} worldVel={c.Velocity.Length,7:F0} screenVel={screenSpeed,7:F0} left={dist,7:F0} " +
                $"target=({c.TargetPosition.X,7:F0},{c.TargetPosition.Y,7:F0}) pos=({c.Position.X,7:F0},{c.Position.Y,7:F0})");
        }
    }

    lag.Sort();
    settle.Sort();
    Console.WriteLine($"=== {label} (viewport {width}x{height}, em={em:F1}, medianHop={medianHop:F1}) ===");
    Console.WriteLine($"  lag/hops  p50={Pct(lag, 0.50):F2}  p90={Pct(lag, 0.90):F2}  max={lag[^1]:F2}  (units of a word hop)");
    Console.WriteLine($"  settle s  p50={PctD(settle, 0.50):F3}  p90={PctD(settle, 0.90):F3}  max={settle[^1]:F3}  n={settle.Count}");
    Console.WriteLine($"  outro zoom trace (last line ends {lastEnd:F2}s):");
    foreach (var z in zoomTrace)
    {
        Console.WriteLine(z);
    }
    Console.WriteLine();
}

static float Dist(SKPoint a, SKPoint b)
{
    var dx = a.X - b.X;
    var dy = a.Y - b.Y;
    return MathF.Sqrt((dx * dx) + (dy * dy));
}

static float Pct(List<float> xs, double p) => xs[Math.Min(xs.Count - 1, (int)(xs.Count * p))];
static double PctD(List<double> xs, double p) => xs[Math.Min(xs.Count - 1, (int)(xs.Count * p))];

// Rap-dense: 1.3 s gaps. Mid-density: 2.0 s. Demo-like: 2.8 s.
var (rapDoc, rapStarts) = BuildDoc(10, 1.3, "Pull the low end up we run the block");
var (midDoc, _) = BuildDoc(10, 2.0, "Pull the low end up we run the block");
var (slowDoc, _) = BuildDoc(10, 2.8, "Pull the low end up we run the block");

var gaps = new List<string>();
for (var i = 0; i + 1 < rapStarts.Length; i++)
{
    gaps.Add((rapStarts[i + 1] - rapStarts[i]).ToString("F2"));
}
Console.WriteLine("rap gaps: " + string.Join(", ", gaps));
Console.WriteLine();

Measure("RAP 1.3s gaps", rapDoc, 1280, 720);
Measure("MID 2.0s gaps", midDoc, 1280, 720);
Measure("SLOW 2.8s gaps", slowDoc, 1280, 720);
