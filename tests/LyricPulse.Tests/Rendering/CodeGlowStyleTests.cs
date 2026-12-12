using System.Collections.Frozen;
using System.Collections.Immutable;
using AwesomeAssertions;
using LyricPulse.App.Tray;
using LyricPulse.Core.Audio;
using LyricPulse.Core.Lyrics;
using LyricPulse.Core.Models;
using LyricPulse.Core.Runtime;
using LyricPulse.Rendering.Color;
using LyricPulse.Rendering.Fonts;
using LyricPulse.Rendering.Host;
using LyricPulse.Rendering.Legibility;
using LyricPulse.Rendering.Shaders;
using LyricPulse.Rendering.Styles;
using LyricPulse.UI.ViewModels;
using SkiaSharp;
using Xunit;

namespace LyricPulse.Tests.Rendering;

/// <summary>
/// Style #16 Code Glow: lyric-to-code tokenizing, spoken-only left-to-right typing, caret-tracking camera with
/// carriage-return whip pans, Reduced Motion, DesktopOverlay corner transparency and registration.
/// </summary>
public sealed class CodeGlowStyleTests
{
    private const float Dt = 1f / 60f;

    // ---------------------------------------------------------------- codifier

    [Fact]
    public void Codifier_TurnsALyricLineIntoChainedCalls_KeepingEverySungWordInOrder()
    {
        var line = Line(0, "But you should know", 0.0, 0.4);
        var spec = CodeGlowCodifier.Codify(line, FrozenSet<string>.Empty);

        string.Concat(spec.Tokens.Select(t => t.Text)).Should().Be("But.you(should, know);");
        spec.Tokens.Where(t => t.Rule == CodeRevealRule.Word).Select(t => t.Text)
            .Should().Equal("But", "you", "should", "know");
        spec.Tokens.Single(t => t.Text == "you").Kind.Should().Be(CodeTokenKind.Method);
        spec.Tokens.Single(t => t.Text == "should").Kind.Should().Be(CodeTokenKind.Identifier);
    }

    [Fact]
    public void Codifier_OpensAConditionForKeywordLines_AndTrimsStrayPunctuation()
    {
        var line = Line(0, "While I would rather,", 0.0, 0.4);
        var spec = CodeGlowCodifier.Codify(line, FrozenSet<string>.Empty);

        string.Concat(spec.Tokens.Select(t => t.Text)).Should().Be("While (I.would(rather)) {");
        spec.Tokens[0].Kind.Should().Be(CodeTokenKind.Keyword);
    }

    [Fact]
    public void Codifier_MarksWordsSungOnSeveralLinesAsPills_OnePerLine()
    {
        var doc = Document(
            Line(0, "Merry christmas please dont call", 0.0, 0.4),
            Line(1, "Merry christmas im not", 3.0, 0.4),
            Line(2, "Nothing repeats here", 6.0, 0.4));
        var repeated = CodeGlowCodifier.FindRepeatedWords(doc);

        repeated.Should().Contain("merry").And.Contain("christmas");
        var spec = CodeGlowCodifier.Codify(doc.Lines[1], repeated);
        spec.HasPill.Should().BeTrue();
        spec.Tokens.Count(t => t.IsPill).Should().Be(1);
        CodeGlowCodifier.Codify(doc.Lines[2], repeated).HasPill.Should().BeFalse();
    }

    [Theory]
    [InlineData("Merry Christmas", "merryChristmas")]
    [InlineData("  bleachers!! ", "bleachers")]
    [InlineData("99 Luftballons", "_99Luftballons")]
    [InlineData("", "untitled")]
    public void Codifier_FunctionNameIsCamelCase(string title, string expected) =>
        CodeGlowCodifier.ToFunctionName(title).Should().Be(expected);

    // ---------------------------------------------------------------- spoken-only typing

    [Fact]
    public void Typing_RevealsOnlySungCharacters_LeftToRight()
    {
        var line = Line(0, "That I died slow", 10.0, 0.6);
        var spec = CodeGlowCodifier.Codify(line, FrozenSet<string>.Empty);

        CodeGlowTyping.ComputeCursor(line, At(9.9), unsynced: false).Should().Be(CodeCursor.NotStarted);
        spec.Tokens.Should().OnlyContain(t => CodeGlowTyping.Reveal(t, CodeCursor.NotStarted) == 0f);

        var previous = -1.0;
        for (var t = 10.0; t <= 12.6; t += 0.05)
        {
            var cursor = CodeGlowTyping.ComputeCursor(line, At(t), unsynced: false);
            var shown = spec.Tokens.Sum(token => CodeGlowTyping.Reveal(token, cursor) * token.Text.Length);
            shown.Should().BeGreaterThanOrEqualTo((float)previous - 1e-4f, "typing never runs backwards");
            previous = shown;

            // No word after the one being sung is visible, and neither is the punctuation that precedes it.
            foreach (var token in spec.Tokens.Where(k => k.WordIndex > cursor.Word && k.Rule != CodeRevealRule.AfterWord))
            {
                CodeGlowTyping.Reveal(token, cursor).Should().Be(0f, $"'{token.Text}' is not sung yet at {t:0.00}s");
            }
        }

        var end = CodeGlowTyping.ComputeCursor(line, At(13.0), unsynced: false);
        end.IsComplete(line.Words.Length).Should().BeTrue();
        spec.Tokens.Should().OnlyContain(t => CodeGlowTyping.Reveal(t, end) == 1f);
    }

    [Fact]
    public void Typing_ClosingPunctuationWaitsForItsWordToFinish()
    {
        var line = Line(0, "Running through the halls", 0.0, 0.6);
        var spec = CodeGlowCodifier.Codify(line, FrozenSet<string>.Empty);
        var close = spec.Tokens.First(t => t.Text == ")");

        CodeGlowTyping.Reveal(close, new CodeCursor(close.WordIndex, 0.5)).Should().Be(0f);
        CodeGlowTyping.Reveal(close, new CodeCursor(close.WordIndex, 1.0)).Should().Be(1f);
    }

    [Fact]
    public void Typing_UnsyncedLyricsShowWholeLines()
    {
        var line = Line(0, "No timing here", 0.0, 0.5);
        CodeGlowTyping.ComputeCursor(line, At(0.0), unsynced: true).IsComplete(3).Should().BeTrue();
    }

    // ---------------------------------------------------------------- camera

    [Fact]
    public void Camera_CarriageReturn_WhipsBackFast_WithLittleOvershoot_AndOpposingScreenVelocity()
    {
        var camera = new CodeGlowCamera();
        camera.SnapTo(new SKPoint(1200f, 0f));
        camera.SetTarget(new SKPoint(80f, 90f), carriageReturn: true);

        var peakSpeed = 0f;
        var minX = float.MaxValue;
        var xAt200 = 0f;
        var screenVxAtPeak = 0f;
        for (var i = 1; i <= 90; i++)
        {
            camera.Step(Dt);
            if (MathF.Abs(camera.Velocity.X) > peakSpeed)
            {
                peakSpeed = MathF.Abs(camera.Velocity.X);
                screenVxAtPeak = camera.ScreenVelocity(1f, 0f).X;
            }

            minX = MathF.Min(minX, camera.Position.X);
            if (i == 12)
            {
                xAt200 = camera.Position.X;
            }
        }

        (1200f - xAt200).Should().BeGreaterThan(1120f * 0.85f, "the whip covers most of the return within 200 ms");
        peakSpeed.Should().BeGreaterThan(4000f, "a whip pan is fast enough to streak through the motion blur");
        screenVxAtPeak.Should().BeGreaterThan(0f, "the scene slides right while the camera swings left");
        minX.Should().BeGreaterThan(80f - (1120f * 0.06f), "overshoot stays small");
        camera.IsAtRest.Should().BeTrue();
        camera.IsWhipping.Should().BeFalse();
    }

    [Fact]
    public void Camera_FollowsATypingCaret_WithOnlyASmallLag()
    {
        var camera = new CodeGlowCamera();
        camera.SnapTo(SKPoint.Empty);
        var caret = 0f;
        for (var i = 0; i < 180; i++)
        {
            caret += 600f * Dt; // a brisk 600 DIP/s typing sweep
            camera.SetTarget(new SKPoint(caret, 0f), carriageReturn: false);
            camera.Step(Dt);
        }

        (caret - camera.Position.X).Should().BeInRange(0f, 600f / CodeGlowCamera.FollowOmega * 2.2f);
        camera.Velocity.X.Should().BeApproximately(600f, 30f);
    }

    [Fact]
    public void Renderer_CameraTracksTheCaretLeftToRight_ThenWhipsOnTheNextLine()
    {
        using var harness = new RenderHarness();
        var renderer = harness.CodeGlow;
        var settings = StageSettings();

        // Demo line 6 "Writing clean code in the dark" runs 14.40 - 17.30 s.
        var xs = new List<float>();
        var carets = new List<float>();
        for (var t = 14.8; t < 16.9; t += 0.25)
        {
            using var _ = harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, t, frames: 15);
            xs.Add(renderer.Camera.Position.X);
            carets.Add(harness.LastCaret.X);
            harness.LastCaret.Row.Should().Be(6);
        }

        carets.Should().BeInAscendingOrder("the caret only moves right while a line is typed");
        xs.Should().BeInAscendingOrder("the camera sweeps with the caret");
        xs[^1].Should().BeGreaterThan(xs[0] + 200f);
        for (var i = 0; i < xs.Count; i++)
        {
            MathF.Abs(xs[i] - carets[i]).Should().BeLessThan(140f, "the camera keeps the caret framed");
        }

        // Carriage return onto "Silver rain on neon glass" (17.30 s): the camera swings back left at speed.
        using (harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 17.36, frames: 6))
        {
        }

        harness.LastCaret.Row.Should().Be(7);
        renderer.Camera.Velocity.X.Should().BeLessThan(-1500f);
        renderer.Camera.IsWhipping.Should().BeTrue();
    }

    // ---------------------------------------------------------------- reduced motion

    [Fact]
    public void ReducedMotion_SnapsTheCameraToTheCaret_AndRequestsNoAnimationFrames()
    {
        using var harness = new RenderHarness { ReducedMotion = true };
        var settings = StageSettings();
        using (harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 15.2, frames: 3))
        {
        }

        var renderer = harness.CodeGlow;
        var target = CodeGlowStyleRenderer.CameraTarget(harness.LastCaret);
        renderer.Camera.Position.X.Should().Be(target.X);
        renderer.Camera.Position.Y.Should().Be(target.Y);
        renderer.Camera.Velocity.Should().Be(SKPoint.Empty);
        renderer.Advance(harness.LastPacket, default).Should().BeFalse("Reduced Motion holds still between lyric changes");
    }

    [Fact]
    public void ReducedMotion_RendersTheSameFrameWithAndWithoutTheShaderPipeline()
    {
        using var plain = new RenderHarness { ReducedMotion = true };
        using var shaded = new RenderHarness { ReducedMotion = true, UseShaderPipeline = true };
        var settings = StageSettings();

        using var a = plain.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 17.36, frames: 4);
        using var b = shaded.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 17.36, frames: 4);
        a.Bytes.AsSpan().SequenceEqual(b.Bytes).Should().BeTrue("no motion blur is applied in Reduced Motion");
    }

    // ---------------------------------------------------------------- rendering

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DesktopOverlay_KeepsFourCornersTransparent_AndDrawsGlowingCode(bool shaderPipeline)
    {
        using var harness = new RenderHarness { UseShaderPipeline = shaderPipeline };
        var settings = StageSettings();

        foreach (var seconds in new[] { 0.9, 4.2, 15.2, 17.9, 33.4 })
        {
            using var bmp = harness.RenderSequence(settings, StageRenderSurfaceMode.DesktopOverlay, seconds);
            CountWarmGlyphPixels(bmp).Should().BeGreaterThan(40, $"sung code glows at {seconds}s");
            bmp.GetPixel(0, 0).Alpha.Should().Be(0);
            bmp.GetPixel(bmp.Width - 1, 0).Alpha.Should().Be(0);
            bmp.GetPixel(0, bmp.Height - 1).Alpha.Should().Be(0);
            bmp.GetPixel(bmp.Width - 1, bmp.Height - 1).Alpha.Should().Be(0);
        }
    }

    [Fact]
    public void DesktopOverlay_SmokeStyleTwoFrameJump_StillDrawsLyrics()
    {
        // Mirrors SmokeTestRunner: wide 640x240 strip, two physics steps 450 ms apart, one CPU-shader render.
        using var harness = new RenderHarness { UseShaderPipeline = true, Width = 640f, Height = 240f };
        using var bmp = harness.RenderSequence(StageSettings(), StageRenderSurfaceMode.DesktopOverlay, 15.2, frames: 2, stepSeconds: 0.45, renderEveryFrame: false);
        var lit = 0;
        for (var y = 0; y < bmp.Height; y += 4)
        {
            for (var x = 0; x < bmp.Width; x += 4)
            {
                lit += bmp.GetPixel(x, y).Alpha > 24 ? 1 : 0;
            }
        }

        lit.Should().BeGreaterThanOrEqualTo(15);
    }

    [Fact]
    public void StageCanvas_IsAPitchBlackOledEditor_WithGlowingCodeAndCaret()
    {
        using var harness = new RenderHarness { Width = 960f, Height = 540f };
        using var bmp = harness.RenderSequence(StageSettings(), StageRenderSurfaceMode.StageCanvas, 16.1, frames: 30);

        // Mostly OLED black: the banking editor may swing code into a corner, but the void dominates the frame.
        int dark = 0, samples = 0;
        for (var y = 0; y < bmp.Height; y += 4)
        {
            for (var x = 0; x < bmp.Width; x += 4)
            {
                var c = bmp.GetPixel(x, y);
                dark += c.Red + c.Green + c.Blue < 60 ? 1 : 0;
                samples++;
            }
        }

        (dark / (float)samples).Should().BeGreaterThan(0.5f, "the stage is a pitch-black OLED void");

        CountWarmGlyphPixels(bmp).Should().BeGreaterThan(150);
        var caret = SampleBrightest(bmp);
        (caret.Red + caret.Green + caret.Blue).Should().BeGreaterThan(600, "the caret burns white-hot");
    }

    [Fact]
    public void InstrumentalGap_PeeksTheTerminal_AndHidesItWhenSingingResumes()
    {
        using var harness = new RenderHarness { Document = CreateGapDocument(), Width = 960f, Height = 540f };
        var settings = StageSettings();
        const int terminalRow = 515;

        int gapLuma;
        using (var gap = harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 20.0, frames: 60))
        {
            gapLuma = RowLuma(gap, terminalRow);
        }

        using var singing = harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 27.0, frames: 60);
        gapLuma.Should().BeGreaterThan(RowLuma(singing, terminalRow) + 4, "the terminal panel slides up during the gap and back down after");
    }

    // ---------------------------------------------------------------- clean file names

    [Theory]
    [InlineData("chaandni - With Abhijay Sharma", "chaandni")]
    [InlineData("Blinding Lights (feat. Someone Else)", "blindingLights")]
    [InlineData("Levitating ft. DaBaby", "levitating")]
    [InlineData("Song Title [Remastered 2011]", "songTitle")]
    [InlineData("Bohemian Rhapsody - Remastered 2011", "bohemianRhapsody")]
    [InlineData("Heroes - Live at Wembley", "heroes")]
    [InlineData("The Quick Brown Fox Jumps Over", "theQuickBrownFox")]
    [InlineData("Supercalifragilisticexpialidocious", "supercalifragilist")]
    public void Codifier_FunctionNameDropsFeaturesAndEditions_AndStaysShort(string title, string expected)
    {
        var name = CodeGlowCodifier.ToFunctionName(title);
        name.Should().Be(expected);
        name.Length.Should().BeLessThanOrEqualTo(CodeGlowCodifier.MaxFunctionNameLength);
    }

    [Fact]
    public void Codifier_KeepsALeadingParenthesisThatIsPartOfTheTitle() =>
        CodeGlowCodifier.CleanTrackTitle("(Don't Fear) The Reaper").Should().Be("(Don't Fear) The Reaper");

    // ---------------------------------------------------------------- intro: terminal boot -> editor

    [Fact]
    public void Intro_BootsTheTerminalBeforeTheFirstLyric_ThenHandsOverToTheEditor()
    {
        using var harness = new RenderHarness { Document = CreateGapDocument(), Width = 960f, Height = 540f };
        var settings = StageSettings();

        var boot = IntroAt(harness, settings, 3.0);
        boot.IsActive.Should().BeTrue("the first lyric is 8 s away");
        boot.EditorReveal.Should().Be(0f, "the editor stays hidden while the terminal boots");
        boot.CountdownSeconds.Should().Be(5);

        var morph = IntroAt(harness, settings, 7.6);
        morph.IsActive.Should().BeTrue();
        morph.EditorReveal.Should().BeInRange(0.4f, 0.55f, "the hand-over runs over the last 0.75 s");

        IntroAt(harness, settings, 8.3).IsActive.Should().BeFalse("lyrics are being typed");
        harness.LastCaret.Line.Should().NotBeNull();
    }

    [Fact]
    public void Intro_ShortIntrosSkipTheTerminal()
    {
        using var harness = new RenderHarness(); // demo song: first lyric at 0.2 s
        IntroAt(harness, StageSettings(), 0.1).IsActive.Should().BeFalse();
    }

    [Fact]
    public void Intro_BootLinesArePacedToFinishBeforeTheHandOver()
    {
        var early = CodeGlowStyleRenderer.ResolveBootReveal(0.4, 8.0, reducedMotion: false);
        early.Command.Should().BeInRange(0.01f, 0.99f, "the command is mid-typing");
        early.Audio.Should().Be(0f);
        early.Meter.Should().Be(0f);

        CodeGlowStyleRenderer.ResolveBootReveal(3.0, 8.0, reducedMotion: false).Should().Be(CodeGlowStyleRenderer.BootReveal.All);

        // A 2.2 s intro compresses the boot so every line is complete when the transition starts.
        CodeGlowStyleRenderer.ResolveBootReveal(2.2 - CodeGlowStyleRenderer.IntroTransitionSeconds, 2.2, reducedMotion: false)
            .Should().Be(CodeGlowStyleRenderer.BootReveal.All);
    }

    [Fact]
    public void Intro_StageFrame_ShowsTheGlowingBootTerminal()
    {
        using var harness = new RenderHarness { Document = CreateGapDocument(), Width = 960f, Height = 540f };
        using var bmp = harness.RenderSequence(StageSettings(), StageRenderSurfaceMode.StageCanvas, 3.0, frames: 30);

        CountWarmGlyphPixels(bmp).Should().BeGreaterThan(150, "the command, status lines and meter glow");
        var centre = bmp.GetPixel(bmp.Width / 2, bmp.Height / 2);
        (centre.Red + centre.Green + centre.Blue).Should().BeGreaterThan(18, "the terminal window floats in the middle of the void");
    }

    [Fact]
    public void ActiveBand_IsNeverDrawnWithoutALineBeingTyped()
    {
        var idle = new CodeGlowStyleRenderer.CaretState(1, 0f, 0f, null, CodeCursor.NotStarted, false, 24f);
        CodeGlowStyleRenderer.ShouldDrawActiveBand(in idle).Should().BeFalse();

        using var harness = new RenderHarness { Document = CreateGapDocument() };
        using (harness.RenderSequence(StageSettings(), StageRenderSurfaceMode.StageCanvas, 12.0, frames: 3))
        {
        }

        CodeGlowStyleRenderer.ShouldDrawActiveBand(harness.LastCaret).Should().BeTrue();
    }

    [Fact]
    public void Intro_ReducedMotion_ShowsTheWholeBootFrameAtOnce_AndCrossfadesWithoutBlur()
    {
        CodeGlowStyleRenderer.ResolveBootReveal(0.05, 8.0, reducedMotion: true).Should().Be(CodeGlowStyleRenderer.BootReveal.All);

        using var plain = new RenderHarness { Document = CreateGapDocument(), ReducedMotion = true };
        using var shaded = new RenderHarness { Document = CreateGapDocument(), ReducedMotion = true, UseShaderPipeline = true };
        var settings = StageSettings();
        using var a = plain.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 7.6, frames: 4);
        using var b = shaded.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 7.6, frames: 4);
        a.Bytes.AsSpan().SequenceEqual(b.Bytes).Should().BeTrue("the crossfade is a plain opacity blend in Reduced Motion");

        // A static boot frame only asks for a new frame when the countdown second ticks over.
        using (plain.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 3.0, frames: 2))
        {
        }

        plain.CodeGlow.Advance(plain.LastPacket, default).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Intro_DesktopOverlay_KeepsFourCornersTransparent(bool shaderPipeline)
    {
        using var harness = new RenderHarness { Document = CreateGapDocument(), UseShaderPipeline = shaderPipeline };
        foreach (var seconds in new[] { 0.6, 1.4, 3.0, 7.6, 7.95 })
        {
            using var bmp = harness.RenderSequence(StageSettings(), StageRenderSurfaceMode.DesktopOverlay, seconds);
            var lit = 0;
            for (var y = 0; y < bmp.Height; y += 4)
            {
                for (var x = 0; x < bmp.Width; x += 4)
                {
                    lit += bmp.GetPixel(x, y).Alpha > 24 ? 1 : 0;
                }
            }

            lit.Should().BeGreaterThan(400, $"the boot terminal or editor is on screen at {seconds}s, never a blank overlay");
            if (seconds <= 3.0)
            {
                CountWarmGlyphPixels(bmp).Should().BeGreaterThan(20, $"the boot command glows at {seconds}s");
            }

            bmp.GetPixel(0, 0).Alpha.Should().Be(0);
            bmp.GetPixel(bmp.Width - 1, 0).Alpha.Should().Be(0);
            bmp.GetPixel(0, bmp.Height - 1).Alpha.Should().Be(0);
            bmp.GetPixel(bmp.Width - 1, bmp.Height - 1).Alpha.Should().Be(0);
        }
    }

    private static CodeGlowStyleRenderer.IntroState IntroAt(RenderHarness harness, AppSettings settings, double seconds)
    {
        using (harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, seconds, frames: 2))
        {
        }

        return CodeGlowStyleRenderer.ResolveIntro(harness.LastPacket, StyleLayoutHelper.ResolveSlice(harness.LastPacket));
    }

    // ---------------------------------------------------------------- gimbal rig

    [Fact]
    public void Rig_LinePose_BanksRightThenLeft_AcrossTheLine()
    {
        var start = CodeGlowCamera.LineRig(0.1f, 1f, 60f, 0f);
        var middle = CodeGlowCamera.LineRig(0.5f, 1f, 60f, 0f);
        var end = CodeGlowCamera.LineRig(0.9f, 1f, 60f, 0f);

        start.RollDegrees.Should().BeGreaterThan(5f);
        start.Skew.Should().BeGreaterThan(0f);
        middle.RollDegrees.Should().BeApproximately(0f, 1e-4f);
        end.RollDegrees.Should().BeLessThan(-5f);
        end.Skew.Should().BeLessThan(0f);
        end.SwayX.Should().BeGreaterThan(start.SwayX, "the sway keeps drifting right through the whole line");
        CodeGlowCamera.LineRig(0f, 1f, 60f, 0f).RollDegrees.Should().BeApproximately(CodeGlowCamera.MaxRollDegrees, 1e-4f);
        CodeGlowCamera.LineRig(0.3f, 1f, 60f, 1f).Zoom.Should().Be(1f + CodeGlowCamera.MaxBeatPush, "beat push-in is capped");
    }

    [Fact]
    public void Camera_BanksOppositeWaysInEachHalfOfALine_AndSettlesWithoutRunaway()
    {
        var camera = new CodeGlowCamera();
        camera.SnapRig(CodeGlowCamera.LineRig(0f, 1f, 60f, 0f));
        float rollAtQuarter = 0f, rollAtThreeQuarters = 0f, swayAtQuarter = 0f, swayAtThreeQuarters = 0f;
        const int typingFrames = 180; // a 3 s line
        for (var i = 0; i <= typingFrames + 240; i++)
        {
            var p = Math.Min(1f, i / (float)typingFrames);
            camera.SetRig(CodeGlowCamera.LineRig(p, 1f, 60f, 0f));
            camera.Step(Dt);

            float.IsFinite(camera.RollDegrees + camera.Skew + camera.SwayX + camera.Zoom).Should().BeTrue();
            MathF.Abs(camera.RollDegrees).Should().BeLessThan(CodeGlowCamera.MaxRollDegrees * 1.2f, "no overshoot runaway");
            MathF.Abs(camera.Skew).Should().BeLessThanOrEqualTo(CodeGlowCamera.SkewLimit);
            camera.ForeshortenX.Should().BeInRange(0.95f, 1f);

            if (i == (int)(typingFrames * 0.3f))
            {
                rollAtQuarter = camera.RollDegrees;
                swayAtQuarter = camera.SwayX;
            }
            else if (i == (int)(typingFrames * 0.85f))
            {
                rollAtThreeQuarters = camera.RollDegrees;
                swayAtThreeQuarters = camera.SwayX;
            }
        }

        rollAtQuarter.Should().BeGreaterThan(2f, "the first half leans right into the line");
        rollAtThreeQuarters.Should().BeLessThan(-2f, "the second half counter-banks left");
        swayAtThreeQuarters.Should().BeGreaterThan(swayAtQuarter);
        camera.RollDegrees.Should().BeApproximately(-CodeGlowCamera.MaxRollDegrees, 0.05f);
        camera.IsAtRest.Should().BeTrue();
    }

    [Fact]
    public void Camera_CarriageReturnPunch_PullsOutSpringsBackAndSettles()
    {
        var camera = new CodeGlowCamera();
        camera.SnapRig(CodeGlowCamera.LineRig(1f, 1f, 60f, 0f));
        camera.SetRig(CodeGlowCamera.LineRig(0f, 1f, 60f, 0f));
        camera.Punch(1f);

        var minZoom = float.MaxValue;
        var maxZoomAfterDip = 0f;
        var maxRoll = float.MinValue;
        for (var i = 0; i < 180; i++)
        {
            camera.Step(Dt);
            if (camera.Zoom < minZoom)
            {
                minZoom = camera.Zoom;
                maxZoomAfterDip = 0f;
            }

            maxZoomAfterDip = MathF.Max(maxZoomAfterDip, camera.Zoom);
            maxRoll = MathF.Max(maxRoll, camera.RollDegrees);
        }

        minZoom.Should().BeInRange(0.955f, 0.985f, "a crisp micro pull-out");
        maxZoomAfterDip.Should().BeInRange(1.003f, 1.03f, "an elastic rebound past 1x");
        maxRoll.Should().BeInRange(CodeGlowCamera.MaxRollDegrees, CodeGlowCamera.MaxRollDegrees * 1.25f, "a slight banking overshoot");
        camera.Zoom.Should().BeApproximately(1f, 0.002f);
    }

    [Fact]
    public void Renderer_RigBanksRightEarlyInALine_AndLeftLate()
    {
        using var harness = new RenderHarness();
        var settings = StageSettings();

        // Demo line 6 "Writing clean code in the dark" starts at 14.40 s; render continuously across it.
        using (harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 15.1, frames: 72))
        {
        }

        harness.CodeGlow.Camera.RollDegrees.Should().BeGreaterThan(1f, "early in the line the editor banks right");

        using (harness.RenderSequence(settings, StageRenderSurfaceMode.StageCanvas, 17.1, frames: 120))
        {
        }

        harness.CodeGlow.Camera.RollDegrees.Should().BeLessThan(-1f, "late in the line it counter-banks left");
    }

    [Fact]
    public void ReducedMotion_LocksTheRigToAStaticTilt()
    {
        using var harness = new RenderHarness { ReducedMotion = true };
        using (harness.RenderSequence(StageSettings(), StageRenderSurfaceMode.StageCanvas, 15.0, frames: 30))
        {
        }

        var camera = harness.CodeGlow.Camera;
        camera.RollDegrees.Should().Be(0f);
        camera.Skew.Should().Be(0f);
        camera.SwayX.Should().Be(0f);
        camera.Zoom.Should().Be(1f);
        CodeGlowStyleRenderer.RigAmplitude(harness.LastPacket).Should().Be(0f);
        harness.CodeGlow.ResolveRoll(harness.LastPacket).Should().Be(CodeGlowStyleRenderer.TiltDegrees);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DesktopOverlay_KeepsCornersTransparent_ThroughTheRigsFullSwing(bool shaderPipeline)
    {
        using var harness = new RenderHarness { UseShaderPipeline = shaderPipeline };
        var maxBank = 0f;
        for (var t = 14.0; t < 17.8; t += 0.1)
        {
            using var bmp = harness.RenderSequence(StageSettings(), StageRenderSurfaceMode.DesktopOverlay, t, frames: 6);
            maxBank = MathF.Max(maxBank, MathF.Abs(harness.CodeGlow.Camera.RollDegrees));
            bmp.GetPixel(0, 0).Alpha.Should().Be(0);
            bmp.GetPixel(bmp.Width - 1, 0).Alpha.Should().Be(0);
            bmp.GetPixel(0, bmp.Height - 1).Alpha.Should().Be(0);
            bmp.GetPixel(bmp.Width - 1, bmp.Height - 1).Alpha.Should().Be(0);
        }

        maxBank.Should().BeGreaterThan(1f, "the overlay still swings");
        maxBank.Should().BeLessThan(CodeGlowCamera.MaxRollDegrees * CodeGlowStyleRenderer.CompactRigAmplitude * 1.3f, "but at a damped ~38% amplitude");
    }

    // ---------------------------------------------------------------- registration

    [Fact]
    public void Registration_IsCodeGlow_AcrossRouterCatalogTrayAndDemo()
    {
        ((int)OverlayStyleId.CodeGlow).Should().Be(15);
        Enum.GetValues<OverlayStyleId>().Should().HaveCount(13);

        using var router = new LyricStyleRouter();
        router.ResolveRenderer(OverlayStyleId.CodeGlow).Should().BeOfType<CodeGlowStyleRenderer>();
        StyleCatalog.GetMetadata(OverlayStyleId.CodeGlow).DisplayName.Should().Be("Code Glow");
        TrayMenuState.GetStyleDisplayName(OverlayStyleId.CodeGlow).Should().Be("Code Glow");
        DemoSongProvider.GetGalleryPreviewPhaseOffset(OverlayStyleId.CodeGlow).TotalSeconds
            .Should().Be(StyleLayoutHelper.GetGalleryPreviewPhaseOffsetSeconds(OverlayStyleId.CodeGlow));
    }

    // ---------------------------------------------------------------- helpers

    private static AppSettings StageSettings() => AppSettings.Default with
    {
        ActiveStyle = OverlayStyleId.CodeGlow,
        AudioVisualizerMode = AudioVisualizerMode.None,
        EdgeGlowMode = EdgeGlowMode.Off
    };

    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    private static LyricLine Line(int index, string text, double start, double secondsPerWord)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var words = parts.Select((w, i) => new LyricWord(
            w,
            At(start + (i * secondsPerWord)),
            At(start + ((i + 1) * secondsPerWord)),
            IsSpaceSeparated: i < parts.Length - 1)).ToImmutableArray();
        return new LyricLine(index, text, At(start), At(start + (parts.Length * secondsPerWord)), words);
    }

    private static LyricsDocument Document(params LyricLine[] lines)
    {
        var track = new TitleNormalizer().CreateIdentity("Merry Christmas", "Bleachers", "Album", TimeSpan.FromSeconds(60));
        return new LyricsDocument(track, LyricsSourceKind.Demo, "Test", TimingKind.WordNative, [.. lines], TimeSpan.Zero, false);
    }

    /// <summary>Plain LRC with a long instrumental gap between 14 s and 26 s.</summary>
    private static LyricsDocument CreateGapDocument()
    {
        const string lrc = "[00:08.00]Yeah, ah\n[00:11.00]I keep on walking down this road tonight\n[00:14.00]Nothing gonna stop me now\n[00:26.00]Back again we ride\n";
        var track = new TitleNormalizer().CreateIdentity("Gap Song", "Tester", "Album", TimeSpan.FromSeconds(40));
        return new LyricsParser().ParseLrc(track, lrc, LyricsSourceKind.Demo, "Test", isFromCache: false);
    }

    /// <summary>Pixels in the glowing syntax inks (amber, orange, warm white, rose): saturated warm and bright.</summary>
    private static int CountWarmGlyphPixels(SKBitmap bitmap)
    {
        var count = 0;
        for (var y = 0; y < bitmap.Height; y += 2)
        {
            for (var x = 0; x < bitmap.Width; x += 2)
            {
                var p = bitmap.GetPixel(x, y);
                if (p.Alpha > 120 && p.Red > 170 && p.Red >= p.Blue + 25)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static int RowLuma(SKBitmap bitmap, int y)
    {
        long sum = 0;
        for (var x = 0; x < bitmap.Width; x++)
        {
            var p = bitmap.GetPixel(x, Math.Min(y, bitmap.Height - 1));
            sum += (p.Red * 3 + p.Green * 6 + p.Blue) / 10;
        }

        return (int)(sum / bitmap.Width);
    }

    private static SKColor SampleBrightest(SKBitmap bmp)
    {
        var best = SKColors.Black;
        for (var y = 0; y < bmp.Height; y += 2)
        {
            for (var x = 0; x < bmp.Width; x += 2)
            {
                var c = bmp.GetPixel(x, y);
                if (c.Red + c.Green + c.Blue > best.Red + best.Green + best.Blue)
                {
                    best = c;
                }
            }
        }

        return best;
    }

    internal sealed class RenderHarness : IDisposable
    {
        private readonly FontAssetRegistry _fonts = new();
        private readonly ShaderLibrary _shaders = new();
        private readonly OffscreenSurfacePool _pool = new();
        private readonly LegibilityPipeline _legibility = new();
        private readonly LyricStyleRouter _router = new();
        private LyricsDocument _doc = new DemoSongProvider(new LyricsParser(), new TitleNormalizer()).GetDemoDocument();

        public LyricsDocument Document
        {
            get => _doc;
            init => _doc = value;
        }

        public bool UseShaderPipeline { get; init; }

        public bool ReducedMotion { get; init; }

        public float Width { get; init; } = 640f;

        public float Height { get; init; } = 360f;

        public CodeGlowStyleRenderer CodeGlow => (CodeGlowStyleRenderer)_router.ResolveRenderer(OverlayStyleId.CodeGlow);

        public CodeGlowStyleRenderer.CaretState LastCaret { get; private set; }

        public FrameRenderPacket LastPacket { get; private set; } = null!;

        public SKBitmap RenderSequence(AppSettings settings, StageRenderSurfaceMode mode, double seconds, int frames = 24, double stepSeconds = Dt, bool renderEveryFrame = true)
        {
            settings = settings with { ReducedMotion = ReducedMotion };
            SKBitmap? last = null;
            for (var step = 0; step < frames; step++)
            {
                var t = seconds - ((frames - 1 - step) * stepSeconds);
                var packet = BuildPacket(settings, mode, TimeSpan.FromSeconds(Math.Max(0.0, t)), renderTime: 10.0 + (step * Dt));
                LastPacket = packet;
                _router.AdvancePhysics(in packet);

                // Render every frame (as the app does), so camera targets come from measured glyphs.
                if (!renderEveryFrame && step < frames - 1)
                {
                    continue;
                }

                last?.Dispose();
                last = RenderFrame(packet);
                LastCaret = CodeGlow.ResolveCaret(packet, StyleLayoutHelper.ResolveSlice(packet), _fonts);
            }

            return last!;
        }

        private SKBitmap RenderFrame(FrameRenderPacket packet)
        {
            var info = new SKImageInfo((int)Width, (int)Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            surface.Canvas.Clear(SKColors.Transparent);
            var ctx = new StyleRenderContext(surface.Canvas, null, _fonts, _shaders, _pool, _legibility, packet, false, UseShaderPipeline, UseShaderPipeline);
            _router.Render(in ctx);
            using var image = surface.Snapshot();
            return SKBitmap.FromImage(image);
        }

        private FrameRenderPacket BuildPacket(AppSettings settings, StageRenderSurfaceMode mode, TimeSpan position, double renderTime)
        {
            var snap = new OverlayPlaybackSnapshot(
                Track: _doc.Track,
                Document: _doc,
                LyricsStatus: LyricsStatus.Synced,
                PlaybackState: MediaPlaybackState.Playing,
                PlayerKind: MediaPlayerKind.Spotify,
                SourceAppUserModelId: "Spotify.exe",
                RawPosition: position,
                EffectivePosition: position,
                ActiveSlice: ActiveLyricSlice.Resolve(_doc, position),
                ActivePalette: AlbumAccentPalette.DemoNeonHorizon,
                TargetPalette: AlbumAccentPalette.DemoNeonHorizon,
                TimingOffset: new TimingOffsetState(_doc.Track.CacheKey, TimeSpan.Zero, false),
                Settings: settings,
                IsPlaying: true,
                IsDemoMode: true,
                IsFullscreenHidden: false,
                PausedSinceUtc: null,
                LastOffsetNudgeUtc: null,
                TrackGeneration: 1,
                SeekGeneration: 0,
                IsOsReducedMotion: false,
                OffsetGeneration: 0,
                IsStageWindowOpen: true,
                AudioMetrics: AudioFrameMetrics.Silent,
                AlbumArt: null);

            return OverlayFrameAdapter.FromPlaybackSnapshot(
                snap,
                viewportWidthDip: Width,
                viewportHeightDip: Height,
                renderScaling: 1.0f,
                renderTimeSeconds: renderTime,
                deltaSeconds: Dt,
                surfaceMode: mode);
        }

        public void Dispose()
        {
            _router.Dispose();
            _legibility.Dispose();
            _pool.Dispose();
            _shaders.Dispose();
            _fonts.Dispose();
        }
    }
}
