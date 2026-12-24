using System.Buffers.Binary;
using System.IO.Compression;
using NightmaresSound.Core;
using Xunit;

namespace NightmaresSound.Tests;

public sealed class EnhancementTests
{
    const int Rate = Recording.Rate;
    static Recording Fixture(int length, Func<int, double> sample)
    {
        float[] data = new float[length * 2];
        for (int i = 0; i < length; i++) data[i * 2] = data[i * 2 + 1] = (float)sample(i);
        return new("fixture.wav", [1, 2, 3], data);
    }
    static double Tone(int i, int hz) => Math.Sin(Math.Tau * hz * i / Rate);
    static AudioProject Analyze(Recording src)
    {
        var fix = AudioEnhancer.Analyze(src, 0, src.Frames);
        return new() { End = src.Frames, Enhancement = fix, Strength = fix.Recommended };
    }
    static double Power(RenderedSound sound, int start, int count) =>
        Enumerable.Range(start, count).Average(i => Math.Pow(sound.SampleAt(i) / 32767.0, 2));
    static double Amplitude(RenderedSound sound, int hz) =>
        Enumerable.Range(Rate / 4, Rate / 2).Average(i => sound.SampleAt(i) * Tone(i, hz)) * 2 / 32767;

    [Fact]
    public void HissFallsWithoutLosingTheUnderlyingSignal()
    {
        var random = new Random(42);
        var src = Fixture(3 * Rate, i => (i < Rate ? 0 : .3 * Tone(i, 600)) + (random.NextDouble() - .5) * .03);
        var project = Analyze(src);
        Assert.True(project.Enhancement!.HasNoise);
        var dry = ProjectRenderer.Render(src, project with { Strength = 0 });
        var wet = ProjectRenderer.Render(src, project);
        Assert.True(Power(wet, 5000, 30000) < Power(dry, 5000, 30000) * .45);
        Assert.InRange(Power(wet, 2 * Rate, Rate / 2), .04, .05);
        Assert.Equal(src.Frames, wet.FrameCount);
        Assert.False(wet.WouldClip);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TargetsOnlyTheWeakBand(bool dull)
    {
        double body = dull ? .14 : .02, detail = dull ? .012 : .12;
        var src = Fixture(Rate, i => body * Tone(i, 240) + .3 * Tone(i, 1200) + detail * Tone(i, 6300));
        var project = Analyze(src);
        Assert.Equal(dull, project.Enhancement!.ClarityDb > 0);
        Assert.Equal(!dull, project.Enhancement.BodyDb > 0);
        var wet = ProjectRenderer.Render(src, project);
        Assert.InRange(Amplitude(wet, 1200), .298, .302);
        Assert.True(dull ? Amplitude(wet, 6300) > detail * 1.1 : Amplitude(wet, 240) > body * 1.1);
        var strong = ProjectRenderer.Render(src, project with { Strength = 100 });
        Assert.True(Amplitude(strong, dull ? 6300 : 240) > Amplitude(wet, dull ? 6300 : 240));
    }

    [Fact]
    public void LevelingNarrowsSustainedDifferencesButKeepsSilence()
    {
        var src = Fixture(5 * Rate, i => (i < Rate ? 0 : i < Rate * 3 ? .06 : .4) * Tone(i, 700));
        var project = Analyze(src);
        Assert.True(project.Enhancement!.HasLeveling);
        var wet = ProjectRenderer.Render(src, project);
        Assert.Equal(0, Power(wet, 0, 40000));
        Assert.InRange(Power(wet, 4 * Rate, 20000) / Power(wet, 2 * Rate, 20000), 5, 30);
    }

    [Fact]
    public void RepairsRepeatedSpikesAndSoftensClippedEdgesWithoutAlteringSource()
    {
        var src = Fixture(Rate, i => i is 3000 or 7500 or 9300 ? .9 : i is >= 12000 and <= 12008 ? 1 : .05 * Tone(i, 800));
        var copy = src.Stereo.ToArray();
        var project = Analyze(src);
        Assert.True(project.Enhancement!.Clicks > 0);
        Assert.True(project.Enhancement.ClippedRuns > 0);
        var wet = ProjectRenderer.Render(src, project);
        Assert.InRange(Math.Abs((int)wet.SampleAt(3000)), 0, 9000);
        Assert.InRange((int)wet.SampleAt(12000), 16000, 30000);
        Assert.Equal(copy, src.Stereo);
    }

    [Fact]
    public void SilenceCleanTonesAndIsolatedHitsSurvive()
    {
        foreach (var src in new[] { Fixture(1, _ => 0), Fixture(Rate, i => .3 * Tone(i, 600)),
            Fixture(Rate * 2, i => i == 800 ? .65 : 0) })
        {
            var p = Analyze(src);
            Assert.False(p.Enhancement!.HasChanges);
            Assert.Equal(ProjectRenderer.Render(src, new() { End = src.Frames }).Pcm16, ProjectRenderer.Render(src, p).Pcm16);
        }
    }

    [Fact]
    public void ProjectRoundTripRetainsStrengthAndOriginalAndBypassesOutsideRange()
    {
        var src = Fixture(2 * Rate, i => .12 * Tone(i, 200) + .4 * Tone(i, 800) + .01 * Tone(i, 4200));
        var p = new AudioProject { Start = 13, End = Rate, Strength = 83, Normalize = true,
            Enhancement = AudioEnhancer.Analyze(src, 13, Rate) };
        var file = Path.GetTempFileName();
        try
        {
            ProjectFile.Save(file, src, p);
            var (original, restored) = ProjectFile.Open(file, (name, data) => new(name, data, src.Stereo));
            Assert.Equal(src.Original, original.Original);
            Assert.Equal(83, restored.Strength);
            Assert.Equal(13, restored.Enhancement!.Start);
            Assert.Equal(ProjectRenderer.Render(src, p).Pcm16, ProjectRenderer.Render(original, restored).Pcm16);
            var outside = restored.Range(0, Rate);
            Assert.False(outside.Covered);
            Assert.Equal(ProjectRenderer.Render(src, outside with { Enhancement = null }).Pcm16, ProjectRenderer.Render(src, outside).Pcm16);
            Assert.Throws<OperationCanceledException>(() => AudioEnhancer.Analyze(src, 0, Rate, new(true)));
            Assert.Throws<OperationCanceledException>(() => ProjectFile.Save(file, src, p, new(true)));
            Assert.Equal(83, ProjectFile.Open(file, (_, _) => src).Item2.Strength);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(0, "null", true)]
    [InlineData(0, "{}", false)]
    [InlineData(3, "null", false)]
    public void LegacyProjectOpensOnlyWithoutConversion(int mode, string result, bool supported)
    {
        var file = Path.GetTempFileName();
        try
        {
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
            {
                using (var data = zip.CreateEntry("original").Open()) data.WriteByte(1);
                using var writer = new StreamWriter(zip.CreateEntry("project.json").Open());
                writer.Write("""{"Name":"clip.wav","Project":{"Version":1,"End":16,"Mode":MODE,"Result":RESULT}}"""
                    .Replace("MODE", mode.ToString()).Replace("RESULT", result));
            }
            var bytes = File.ReadAllBytes(file);
            AudioProject Open() => ProjectFile.Open(file, (_, _) => Fixture(16, _ => 0)).Item2;
            if (supported) Assert.Equal(16, Open().End);
            else Assert.Contains("Import the original", Assert.Throws<InvalidDataException>(Open).Message);
            Assert.Equal(bytes, File.ReadAllBytes(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ComparisonMatchesVolumeAndSwitchesWithoutResettingPositionOrChangingExport()
    {
        var src = Fixture(1300, i => (i - 650) / 1500.0);
        var p = new AudioProject { End = src.Frames, Channels = 1 };
        var before = ProjectRenderer.Render(src, p);
        var after = ProjectRenderer.Render(src, p with { Gain = -6 });
        var original = after.Pcm16.ToArray();
        var loop = new ComparisonLoop(before, after, false);
        byte[] chunk = new byte[1000];
        Assert.Equal(1000, loop.Read(chunk));
        Assert.InRange(Math.Abs(BinaryPrimitives.ReadInt16LittleEndian(chunk) - after.SampleAt(0)), 0, 2);
        loop.After = true;
        loop.Read(chunk);
        Assert.Equal(after.SampleAt(999), BinaryPrimitives.ReadInt16LittleEndian(chunk.AsSpan(998)));
        loop.Read(chunk);
        Assert.Equal(after.SampleAt(199), BinaryPrimitives.ReadInt16LittleEndian(chunk.AsSpan(998)));
        Assert.Equal(original, after.Pcm16);
    }
}
