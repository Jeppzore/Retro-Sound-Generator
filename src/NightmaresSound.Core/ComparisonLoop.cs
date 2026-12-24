using System.Buffers.Binary;
using NAudio.Dsp;

namespace NightmaresSound.Core;

// Both previews share one frame cursor. Only the target changes on the UI thread.
public sealed class ComparisonLoop
{
    readonly RenderedSound before, after;
    readonly double beforeGain, afterGain, step;
    volatile bool useAfter;
    double mix;
    int position;
    public bool After { get => useAfter; set => useAfter = value; }
    public int SampleRate => before.SampleRate;
    public int Channels => before.Channels;
    public int FrameCount => before.FrameCount;

    public ComparisonLoop(RenderedSound before, RenderedSound after, bool startAfter)
    {
        if (before.SampleRate != after.SampleRate || before.Channels != after.Channels ||
            before.FrameCount == 0 || before.FrameCount != after.FrameCount)
            throw new ArgumentException("Comparison clips must cover the same passage and format.");
        this.before = before;
        this.after = after;
        useAfter = startAfter;
        mix = startAfter ? 1 : 0;
        step = 1 / (.005 * SampleRate);
        double a = Loudness(before), b = Loudness(after);
        beforeGain = a > b && b > 1e-6 ? b / a : 1;
        afterGain = b > a && a > 1e-6 ? a / b : 1;
    }

    // Approximate perceived level over the same short loop. Only attenuate, never boost.
    static double Loudness(RenderedSound clip)
    {
        double energy = 0;
        for (int c = 0; c < clip.Channels; c++)
        {
            var shelf = BiQuadFilter.HighShelf(clip.SampleRate, 1680, 1, 4);
            var highPass = BiQuadFilter.HighPassFilter(clip.SampleRate, 38, .5f);
            for (int i = 0; i < clip.FrameCount; i++)
            {
                double x = highPass.Transform(shelf.Transform(clip.SampleAt(i, c) / 32768f));
                energy += x * x;
            }
        }
        return Math.Sqrt(energy / (clip.FrameCount * clip.Channels));
    }

    public int Read(Span<byte> buffer)
    {
        int bytes = buffer.Length - buffer.Length % (2 * Channels);
        for (int offset = 0; offset < bytes;)
        {
            mix = useAfter ? Math.Min(1, mix + step) : Math.Max(0, mix - step);
            for (int c = 0; c < Channels; c++, offset += 2)
            {
                double sample = double.Lerp(before.SampleAt(position, c) * beforeGain,
                    after.SampleAt(position, c) * afterGain, mix);
                BinaryPrimitives.WriteInt16LittleEndian(buffer[offset..], (short)Math.Round(sample));
            }
            if (++position == FrameCount) position = 0;
        }
        return bytes;
    }
}
