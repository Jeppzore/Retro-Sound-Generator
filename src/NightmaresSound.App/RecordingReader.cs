using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NightmaresSound.Core;

namespace NightmaresSound.App;

public static class RecordingReader
{
    public static Recording Open(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > Recording.MaxBytes)
            throw new InvalidDataException("Choose a recording up to 256 MB.");
        return Decode(Path.GetFileName(path), File.ReadAllBytes(path), token);
    }

    public static Recording Decode(string name, byte[] bytes, CancellationToken token)
    {
        string type = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".wav" => "audio/wav",
            _ => throw new InvalidDataException("Choose MP3, M4A or WAV audio.")
        };
        token.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream(bytes, false);
        using var reader = new StreamMediaFoundationReader(buffer, new MediaFoundationReader.MediaFoundationReaderSettings(), type, name);
        ISampleProvider provider = reader.ToSampleProvider();
        if (provider.WaveFormat.Channels == 1) provider = provider.ToStereo();
        if (provider.WaveFormat.Channels != 2) throw new InvalidDataException("Choose a mono or stereo file.");
        if (provider.WaveFormat.SampleRate != Recording.Rate)
            provider = new WdlResamplingSampleProvider(provider, Recording.Rate);
        int estimate = (int)Math.Clamp(reader.TotalTime.TotalSeconds * Recording.Rate * 2, 16384, Recording.MaxFrames * 2);
        var samples = new float[estimate];
        float[] chunk = new float[16384];
        int used = 0, n;
        while ((n = provider.Read(chunk)) > 0)
        {
            token.ThrowIfCancellationRequested();
            if (used + n > Recording.MaxFrames * 2) throw new InvalidDataException("Choose a recording up to 30 minutes.");
            if (used + n > samples.Length) Array.Resize(ref samples, Math.Min(Recording.MaxFrames * 2, Math.Max(used + n, samples.Length + samples.Length / 4)));
            Array.Copy(chunk, 0, samples, used, n);
            used += n;
        }
        if (used < 2) throw new InvalidDataException("The file contains no decodable audio.");
        Array.Resize(ref samples, used);
        return new(name, bytes, samples);
    }
}
