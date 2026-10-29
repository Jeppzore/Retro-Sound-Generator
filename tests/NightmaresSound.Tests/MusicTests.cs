using System.Text.Json.Nodes;
using NightmaresSound.Core;
using Xunit;

namespace NightmaresSound.Tests;

public sealed class MusicTests
{
    [Fact]
    public void EveryPresetStartsAtMinusSixDb()
        => Assert.All(SoundCatalog.Profiles, p => Assert.Equal(-6, SoundCatalog.Create(p.Id).OutputDb));

    [Theory]
    [InlineData("soothing", 80, 24)]
    [InlineData("church", 72, 26.6666666667)]
    public void ScoresDevelopAndStayWithinEightBars(string id, int tempo, double seconds)
    {
        var music = new MusicSettings { CompositionId = id, Tempo = tempo };
        Assert.Equal(seconds, MusicCatalog.CycleSeconds(music), 7);
        foreach (int key in Enumerable.Range(0, 12))
        foreach (int bpm in new[] { 72, 80, 200 })
        {
            var settings = music with { Key = key, Tempo = bpm };
            double cycle = MusicCatalog.CycleSeconds(settings);
            Assert.InRange(MusicCatalog.Duration(settings, false), cycle, 30);
            foreach (var part in MusicCatalog.Parts(settings))
            {
                Assert.All(part.Notes, n => Assert.InRange(n.StartSeconds, 0, cycle - .001));
                Assert.All(part.Notes, n => Assert.True(n.StartSeconds + n.GateSeconds <= cycle));
            }
        }
        var melody = MusicCatalog.Parts(music)[2].Notes;
        var first = melody.Where(n => n.StartSeconds < seconds / 2).Select(n => n.MidiNote).ToArray();
        var second = melody.Where(n => n.StartSeconds >= seconds / 2).Select(n => n.MidiNote).ToArray();
        Assert.False(first.SequenceEqual(second));
    }

    [Theory]
    [InlineData("music-soothing")]
    [InlineData("music-church")]
    public void MusicRoundTripsExportsLoopsAndCancels(string id)
    {
        var recipe = SoundCatalog.Create(id) with { SampleRate = 48000, Channels = 2 };
        var renderer = new SoundRenderer();
        var sound = renderer.Render(recipe);
        Assert.Equal(sound.Pcm16, renderer.Render(RecipeFile.Deserialize(RecipeFile.Serialize(recipe))).Pcm16);
        Assert.Equal((int)Math.Round(MusicCatalog.CycleSeconds(recipe.Music!) * recipe.SampleRate), sound.FrameCount);
        Assert.False(sound.WouldClip);
        for (int channel = 0; channel < 2; channel++)
            Assert.InRange(Math.Abs(sound.SampleAt(0, channel) - sound.SampleAt(sound.FrameCount - 1, channel)), 0, 1500);
        using var stream = new MemoryStream();
        WavExporter.Write(stream, sound);
        Assert.Equal(sound.Pcm16, stream.ToArray().AsSpan(44).ToArray());
        var oneShot = renderer.Render(recipe with { Loop = false });
        Assert.InRange(oneShot.DurationSeconds, sound.DurationSeconds, 30);
        Assert.Equal(0, oneShot.SampleAt(oneShot.FrameCount - 1));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Null(renderer.TryRender(recipe, cancelled.Token));
        using var duringRender = new CancellationTokenSource();
        duringRender.CancelAfter(10);
        Assert.Null(renderer.TryRender(recipe, duringRender.Token));
        var randomized = RecipeRandomizer.Randomize(recipe, 123);
        Assert.Equal(recipe.Music, randomized.Music);
        Assert.Equal(recipe.OutputDb, randomized.OutputDb);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void LegacyGainAndAudioArePreserved(int version)
    {
        var recipe = SoundCatalog.Create("impact") with { OutputDb = 0 };
        var json = JsonNode.Parse(RecipeFile.Serialize(recipe))!.AsObject();
        json["Version"] = version;
        json.Remove("Music");
        json.Remove("OutputDb"); // The legacy default was 0 dB.
        var migrated = RecipeFile.Deserialize(json.ToJsonString());
        Assert.Equal(3, migrated.Version);
        Assert.Equal(0, migrated.OutputDb);
        Assert.Equal(new SoundRenderer().Render(recipe).Pcm16, new SoundRenderer().Render(migrated).Pcm16);
    }

    [Fact]
    public void InvalidMusicIsRejected()
    {
        var recipe = SoundCatalog.Create("music-church");
        foreach (var settings in new[] { recipe.Music! with { Tempo = 71 }, recipe.Music! with { Tempo = 201 },
            recipe.Music! with { Key = 12 }, recipe.Music! with { CompositionId = "missing" } })
            Assert.Throws<InvalidDataException>(() => RecipeValidator.Validate(recipe with { Music = settings }));
        Assert.Throws<InvalidDataException>(() => RecipeValidator.Validate(recipe with { Instrument = new() }));
        Assert.Throws<InvalidDataException>(() => RecipeValidator.Validate(recipe with { Music = null }));
    }
}
