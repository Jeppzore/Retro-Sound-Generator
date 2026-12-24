using NAudio.Wave;
using NightmaresSound.Core;

namespace NightmaresSound.App;

public sealed class PcmLoopProvider(RenderedSound sound, bool loop, int startFrame = 0) : IWaveProvider
{
    private readonly PcmPlaybackCursor cursor = new(sound, loop, startFrame);
    public WaveFormat WaveFormat { get; } = new(sound.SampleRate, 16, sound.Channels);
    public int Read(Span<byte> buffer) => cursor.Read(buffer);
    public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
}

sealed class ComparisonProvider(ComparisonLoop loop) : IWaveProvider
{
    public WaveFormat WaveFormat { get; } = new(loop.SampleRate, 16, loop.Channels);
    public int Read(Span<byte> buffer) => loop.Read(buffer);
    public int Read(byte[] buffer, int offset, int count) => loop.Read(buffer.AsSpan(offset, count));
}

public interface IAudioPreview : IDisposable
{
    event Action<string?>? Stopped;
    void Play(RenderedSound sound, bool loop);
    void Stop();
}

public sealed class AudioPreview : IAudioPreview
{
    private IWavePlayer? player;
    public event Action<string?>? Stopped;

    public void Play(RenderedSound sound, bool loop) => Play(sound, loop, 0);

    public void Play(RenderedSound sound, bool loop, int startFrame) => Start(new PcmLoopProvider(sound, loop, startFrame));

    public void Play(ComparisonLoop comparison) => Start(new ComparisonProvider(comparison));

    void Start(IWaveProvider provider)
    {
        Stop();
        IWavePlayer? device = null;
        try
        {
            device = new WasapiPlayerBuilder().Build();
            player = device;
            device.PlaybackStopped += (_, args) =>
            {
                if (!ReferenceEquals(player, device)) return;
                player = null;
                string? message = args.Exception?.Message;
                try { device.Dispose(); }
                catch (Exception ex) { message ??= ex.Message; }
                Stopped?.Invoke(message);
            };
            device.Init(provider);
            device.Play();
        }
        catch
        {
            player = null;
            device?.Dispose();
            throw;
        }
    }

    public void Stop()
    {
        var device = player;
        player = null;
        if (device is null) return;
        try { device.Stop(); }
        finally { device.Dispose(); }
    }

    public void Dispose() => Stop();
}
