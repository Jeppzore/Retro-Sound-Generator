using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NightmaresSound.Core;

public sealed record Recording(string Name, byte[] Original, float[] Stereo)
{
    public const int Rate = 44100;
    public const int MaxFrames = 30 * 60 * Rate;
    public const int MaxBytes = 256 * 1024 * 1024;
    public int Frames => Stereo.Length / 2;
}

public sealed record AudioProject
{
    public int Version { get; init; } = 2;
    public int Start { get; init; }
    public int End { get; init; }
    public int Rate { get; init; } = Recording.Rate;
    public int Channels { get; init; } = 2;
    public bool Loop { get; init; }
    public bool Normalize { get; init; }
    public bool Linked { get; init; }
    public double Pitch { get; init; }
    public double Speed { get; init; } = 1;
    public double Gain { get; init; }
    public Enhancement? Enhancement { get; init; }
    public int Strength { get; init; }
    public EffectSettings Effects { get; init; } = new() { HighPassHz = 0, LowPassHz = 20000 };
    [JsonIgnore] public double Seconds => (End - Start) / (double)Recording.Rate;
    [JsonIgnore] public bool Covered => Enhancement is { } e && Start >= e.Start && End <= e.End;
    public AudioProject Range(int start, int end) => this with { Start = start, End = end };

    public void Validate(int frames)
    {
        static void Check(bool valid)
        {
            if (!valid) throw new InvalidDataException("Invalid audio project, selection or setting.");
        }
        Check(Version is 1 or 2 && frames is > 0 and <= Recording.MaxFrames && Start >= 0 && End > Start && End <= frames);
        Check(Rate is 44100 or 48000 && Channels is 1 or 2);
        Check(Speed is >= .25 and <= 4 && Pitch is >= -24 and <= 24 && Gain is >= -60 and <= 6 && Strength is >= 0 and <= 100);
        Check(Effects is
        {
            LowPassHz: >= 40 and <= 20000, HighPassHz: >= 0 and <= 8000, Saturation: >= 0 and <= 1,
            BitDepth: >= 4 and <= 16, DelaySeconds: >= .01 and <= 1, DelayMix: >= 0 and <= .8, DelayFeedback: >= 0 and <= .75,
            TremoloHz: >= 0 and <= 30, TremoloDepth: >= 0 and <= 1, VibratoHz: >= 0 and <= 20, VibratoSemitones: >= 0 and <= 2
        });
        if (Enhancement != null) Check(Version == 2 && Enhancement.Valid(frames));
    }
}

public static class ProjectFile
{
    record Manifest(string Name, AudioProject Project);
    public static void Save(string path, Recording source, AudioProject project, CancellationToken token = default)
    {
        project.Validate(source.Frames);
        AtomicFile.Write(path, stream =>
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, true);
            void Write(string name, ReadOnlySpan<byte> data)
            {
                using var output = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                while (!data.IsEmpty)
                {
                    token.ThrowIfCancellationRequested();
                    int size = Math.Min(65536, data.Length);
                    output.Write(data[..size]);
                    data = data[size..];
                }
            }
            var json = JsonSerializer.SerializeToUtf8Bytes(new Manifest(source.Name, project));
            if (json.Length > 64 << 20) throw new InvalidDataException("The project has too many edits to save.");
            Write("project.json", json);
            Write("original", source.Original);
            token.ThrowIfCancellationRequested();
        });
    }

    public static (Recording, AudioProject) Open(string path, Func<string, byte[], Recording> decode, CancellationToken token = default)
    {
        using var zip = ZipFile.OpenRead(path);
        void Read(ZipArchiveEntry entry, Span<byte> data)
        {
            using var stream = entry.Open();
            while (!data.IsEmpty)
            {
                token.ThrowIfCancellationRequested();
                int size = Math.Min(65536, data.Length);
                stream.ReadExactly(data[..size]);
                data = data[size..];
            }
            if (stream.ReadByte() != -1) throw new InvalidDataException("Unexpected project data.");
        }
        byte[] Bytes(string name, int max)
        {
            if (zip.GetEntry(name) is not { } entry || entry.Length > max) throw new InvalidDataException($"Missing or oversized {name}.");
            byte[] data = new byte[entry.Length];
            Read(entry, data);
            return data;
        }
        var json = Bytes("project.json", 64 << 20);
        // Old projects may have saved conversion data even in Original playback mode.
        using var document = JsonDocument.Parse(json);
        var project = document.RootElement.GetProperty("Project");
        if (zip.GetEntry("clean.f32") != null ||
            (project.TryGetProperty("Result", out var result) && result.ValueKind != JsonValueKind.Null) ||
            (project.TryGetProperty("Mode", out var mode) && mode.GetInt32() != 0))
            throw new InvalidDataException("Medieval Conversion projects are no longer supported. Import the original recording to enhance it.");
        if (document.Deserialize<Manifest>() is not { Project: { } p, Name: { Length: > 0 and < 512 } name })
            throw new InvalidDataException("Missing project details.");
        var source = decode(Path.GetFileName(name), Bytes("original", Recording.MaxBytes));
        p.Validate(source.Frames);
        return (source, p with { Version = 2 });
    }
}
