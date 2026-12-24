using NightmaresSound.Core;
using Xunit;

namespace NightmaresSound.Tests;

public sealed class ProjectTests
{
    static Recording Clip(int frames = 44100)
    {
        float[] data = new float[frames * 2];
        data[0] = .5f;
        data[^1] = -.5f;
        return new("clip.wav", [1, 2], data);
    }

    [Fact]
    public void RangeIsHalfOpenAndWavMatchesPreview()
    {
        var source = Clip(44100 * 36);
        source.Stereo[^4] = .25f;
        var project = new AudioProject { Start = source.Frames - 44100, End = source.Frames - 1 };
        var output = ProjectRenderer.Render(source, project);
        Assert.Equal(44099, output.FrameCount);
        Assert.Equal(8192, output.SampleAt(44098, 0));
        Assert.Equal(0, output.SampleAt(44098, 1));
        using var wav = new MemoryStream();
        WavExporter.Write(wav, output);
        Assert.Equal(output.Pcm16, wav.ToArray()[44..]);
    }

    [Theory]
    [InlineData(1, -12, false, 44100, 176400)]
    [InlineData(.5, -12, true, 44100, 352800)]
    [InlineData(2, 0, false, 48000, 96000)]
    public void TimeMapping(double speed, double pitch, bool linked, int rate, int expected)
    {
        var source = Clip(44100 * 4);
        Array.Fill(source.Stereo, .15f);
        var project = new AudioProject { End = source.Frames, Rate = rate, Pitch = pitch, Speed = speed, Linked = linked, Channels = 1 };
        var output = ProjectRenderer.Render(source, project);
        Assert.Equal(expected, output.FrameCount);
        Assert.True(output.SampleAt(expected - 2000) > 1000);
    }

    [Fact]
    public void LateSelectionAndFullFiveMinuteOutputAgree()
    {
        var source = Clip(Recording.Rate * 300);
        var project = new AudioProject { End = source.Frames, Rate = 48000, Channels = 1 };
        var all = ProjectRenderer.Render(source, project);
        var last = ProjectRenderer.Render(source, project.Range(297 * Recording.Rate, source.Frames));
        Assert.Equal(144000, last.FrameCount);
        Assert.Equal(14400000, all.FrameCount);
        var cursor = new PcmPlaybackCursor(all, true, all.FrameCount - last.FrameCount);
        var tail = new byte[last.Pcm16.Length];
        Assert.Equal(tail.Length, cursor.Read(tail));
        Assert.True(tail.AsSpan().SequenceEqual(all.Pcm16.AsSpan(all.Pcm16.Length - tail.Length)));
        Assert.Equal(2, cursor.Read(tail.AsSpan(0, 2)));
        Assert.Equal(all.Pcm16[0], tail[0]);
    }

    [Fact]
    public void LoopBoundaryMatchesAndCancellationDoesNotPublish()
    {
        var src = Clip();
        var project = new AudioProject { End = src.Frames, Loop = true, Normalize = true };
        var sound = ProjectRenderer.Render(src, project);
        Assert.Equal(sound.SampleAt(0), sound.SampleAt(sound.FrameCount - 1));
        Assert.Throws<OperationCanceledException>(() => ProjectRenderer.Render(src, project, new(true)));
    }
}
