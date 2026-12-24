using System.IO;
using NAudio.Wave;
using NightmaresSound.App;
using NightmaresSound.Core;
using Xunit;

namespace NightmaresSound.DesktopTests;

public sealed class ImportTests
{
    static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
    static string Harp => Path.Combine(Root, "src/NightmaresSound.Core/Samples/harp-60.wav");

    [Fact]
    public void EnhancementProtectsAnAcousticDecayAndReducesAddedNoise()
    {
        var clean = RecordingReader.Open(Harp, default);
        var original = AudioEnhancer.Analyze(clean, 0, clean.Frames);
        Assert.False(original.HasLeveling);
        Assert.False(original.HasNoise);
        var random = new Random(421);
        var damaged = clean with { Stereo = clean.Stereo.Select(x => x + (random.NextSingle() - .5f) * .03f).ToArray() };
        var fix = AudioEnhancer.Analyze(damaged, 0, damaged.Frames);
        Assert.True(fix.HasNoise);
        Assert.False(fix.HasLeveling);
        var wet = ProjectRenderer.Render(damaged, new() { End = damaged.Frames, Enhancement = fix, Strength = fix.Recommended });
        double inputError = 0, outputError = 0;
        for (int i = 0; i < clean.Frames; i++)
        {
            double reference = clean.Stereo[i * 2];
            inputError += Math.Pow(damaged.Stereo[i * 2] - reference, 2);
            outputError += Math.Pow(wet.SampleAt(i) / 32767.0 - reference, 2);
        }
        Assert.True(outputError < inputError * .8, $"Residual error {outputError / inputError:P2}");
    }

    [Theory]
    [InlineData(".mp3")]
    [InlineData(".m4a")]
    public void WindowsDecoderReadsCompressedAudioFromMemory(string extension)
    {
        using var sample = new WaveFileReader(Harp);
        using var output = new MemoryStream();
        var provider = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(sample.ToSampleProvider(), 44100).ToStereo().ToWaveProvider16();
        if (extension == ".mp3") MediaFoundationEncoder.EncodeToMp3(provider, output, 128000);
        else MediaFoundationEncoder.EncodeToAac(provider, output, 128000);
        var source = RecordingReader.Decode("sample" + extension, output.ToArray(), default);
        Assert.InRange(source.Frames / 44100.0, sample.TotalTime.TotalSeconds - .1, sample.TotalTime.TotalSeconds + .15);
        Assert.Contains(source.Stereo, x => x > .001f);
        var clip = ProjectRenderer.Render(source, new() { End = 4410 });
        Assert.Equal(4410, clip.FrameCount);
    }

    [Fact]
    public void IndependentPitchAndSpeedPreserveDifferentProperties()
    {
        var src = RecordingReader.Open(Harp, default);
        var p = new AudioProject { End = src.Frames, Channels = 1 };
        var original = ProjectRenderer.Render(src, p);
        var slower = ProjectRenderer.Render(src, p with { Speed = .5 });
        var lower = ProjectRenderer.Render(src, p with { Pitch = -12 });
        var linked = ProjectRenderer.Render(src, p with { Pitch = -12, Speed = .5, Linked = true });
        static double Period(RenderedSound sound, int min, int max)
        {
            double Difference(int lag)
            {
                double sum = 0;
                for (int i = 7000; i < 17000; i++)
                {
                    double d = sound.SampleAt(i) - sound.SampleAt(i + lag);
                    sum += d*d;
                }
                return sum;
            }
            return Enumerable.Range(min, max - min).MinBy(Difference);
        }
        double period = Period(original, 120, 220);
        Assert.InRange(Period(slower,120,220)/period,.96,1.04);
        Assert.InRange(Period(lower,240,440)/period,1.93,2.07);
        Assert.InRange(Period(linked,240,440)/period,1.93,2.07);
        Assert.Equal(original.FrameCount, lower.FrameCount);
        Assert.Equal(original.FrameCount*2, slower.FrameCount);
        Assert.Equal(slower.FrameCount, linked.FrameCount);
    }

    [Fact]
    public void InvalidCompressedFileIsRejected()
    {
        Assert.NotNull(Record.Exception(() => RecordingReader.Decode("broken.m4a", [1, 2, 3, 4], default)));
    }
}
