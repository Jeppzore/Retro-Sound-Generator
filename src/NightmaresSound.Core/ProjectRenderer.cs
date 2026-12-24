using SoundTouch;

namespace NightmaresSound.Core;

public static class ProjectRenderer
{
    const int Rate = Recording.Rate;
    const int Block = 8192;

    public static RenderedSound Render(Recording source, AudioProject p, CancellationToken token = default)
    {
        p.Validate(source.Frames);
        token.ThrowIfCancellationRequested();
        long frames = Math.Max(1, (long)Math.Round(p.Seconds * p.Rate / p.Speed));
        if (frames * p.Channels > 256L * 1024 * 1024)
            throw new InvalidDataException("Output would exceed 512 MB. Choose a shorter section or faster speed.");
        var output = new byte[frames * p.Channels * 2];
        double peak = 0;
        // A peak pass avoids a second full-length floating-point copy of a long recording.
        bool enhanced = p.Covered && p.Strength > 0 && p.Enhancement!.HasChanges;
        if (p.Normalize || enhanced) Process((i, x) => peak = Math.Max(peak, Math.Abs(x)));
        // Reserve headroom for corrective boosts. Explicit output gain is still applied last.
        double scale = p.Normalize && peak > 1e-10 ? Math.Pow(10, -.05) / peak : peak > 1 ? .999 / peak : 1;
        double gain = Math.Pow(10, p.Gain / 20) * scale;
        double pre = 0;
        Process((i, x) =>
        {
            double sample = x * gain;
            pre = Math.Max(pre, Math.Abs(sample));
            short s = (short)Math.Round(Math.Clamp(sample, -1, 1) * 32767);
            output[2 * i] = (byte)s;
            output[2 * i + 1] = (byte)(s >> 8);
        });
        double Db(double v) => v == 0 ? double.NegativeInfinity : 20 * Math.Log10(v);
        return new(output, p.Rate, p.Channels, Db(Math.Min(pre, 1)), Db(pre), pre > 1);

        void Process(Action<int, double> write)
        {
            int position = 0;
            var filter = new ProjectEffects(p);
            var scratch = new float[Block * 2];
            int seam = p.Loop ? Math.Min(p.Rate / 100, (int)frames / 4) : 0;
            var head = new double[seam * p.Channels];
            var tail = new double[head.Length];
            void Consume(int count)
            {
                for (int i = 0; i < count && position < frames; i++, position++)
                {
                    for (int c = 0; c < p.Channels; c++)
                    {
                        double x = p.Channels == 1 ? (scratch[2 * i] + scratch[2 * i + 1]) * .5 : scratch[2 * i + c];
                        x = filter.Next(x, position, c);
                        int idx = position * p.Channels + c;
                        if (position < seam) head[idx] = x;
                        else if (position >= frames - seam) tail[idx - ((int)frames - seam) * p.Channels] = x;
                        else write(idx, x);
                    }
                }
            }

            var processor = new SoundTouchProcessor
            {
                Channels = 2,
                SampleRate = Rate,
                Rate = (double)Rate / p.Rate * (p.Linked ? p.Speed : 1),
                Tempo = p.Linked ? 1 : p.Speed,
                PitchSemiTones = p.Linked ? 0 : p.Pitch
            };
            bool bypass = p.Speed == 1 && p.Rate == Rate && (p.Pitch == 0 || p.Linked);
            void Drain()
            {
                while (processor.AvailableSamples > 0)
                {
                    token.ThrowIfCancellationRequested();
                    Consume(processor.ReceiveSamples(scratch, Block));
                }
            }
            foreach (var chunk in Mix(source, p, token))
            {
                if (bypass) { chunk.CopyTo(scratch); Consume(chunk.Length / 2); }
                else { processor.PutSamples(chunk.Span, chunk.Length / 2); Drain(); }
            }
            if (!bypass) { processor.Flush(); Drain(); }
            for (int i = 0; i < seam; i++)
                for (int c = 0; c < p.Channels; c++)
                {
                    int j = i * p.Channels + c;
                    double center = (head[c] + tail[tail.Length - p.Channels + c]) * .5;
                    double w = (double)i / seam;
                    write(j, center + (head[j] - center) * w);
                    write(((int)frames - seam) * p.Channels + j, tail[j] + (center - tail[j]) * (i + 1) / seam);
                }
        }
    }

    static IEnumerable<ReadOnlyMemory<float>> Mix(Recording source, AudioProject p, CancellationToken token)
    {
        if (p.Covered && p.Strength > 0 && p.Enhancement!.HasChanges)
            return AudioEnhancer.Process(source, p, token);
        return Original();

        IEnumerable<ReadOnlyMemory<float>> Original()
        {
            for (int start = p.Start; start < p.End; start += Block)
            {
                token.ThrowIfCancellationRequested();
                yield return source.Stereo.AsMemory(start * 2, Math.Min(Block, p.End - start) * 2);
            }
        }
    }

    sealed class ProjectEffects(AudioProject p)
    {
        readonly EffectSettings fx = p.Effects;
        readonly double[] low = new double[2], high = new double[2];
        readonly double[] delay = new double[Math.Max(1, (int)(p.Rate * p.Effects.DelaySeconds)) * p.Channels];
        readonly double[] vibrato = new double[(p.Rate / 10) * p.Channels];
        readonly double cut = 1 - Math.Exp(-2 * Math.PI * p.Effects.LowPassHz / p.Rate);
        readonly double bass = 1 - Math.Exp(-2 * Math.PI * p.Effects.HighPassHz / p.Rate);
        public double Next(double x, int frame, int channel)
        {
            int idx = frame * p.Channels + channel;
            if (fx.VibratoSemitones > 0 && fx.VibratoHz > 0)
            {
                vibrato[idx % vibrato.Length] = x;
                double depth = Math.Min(.045, fx.VibratoSemitones * .009 / fx.VibratoHz);
                double read = (frame - depth * p.Rate * (1 + Math.Sin(2 * Math.PI * fx.VibratoHz * frame / p.Rate)));
                int pos = (int)Math.Floor(read);
                int a = ((pos * p.Channels + channel) % vibrato.Length + vibrato.Length) % vibrato.Length;
                x = vibrato[a] + (vibrato[(a + p.Channels) % vibrato.Length] - vibrato[a]) * (read - pos);
            }
            if (fx.LowPassHz < 20000)
                x = low[channel] += cut * (x - low[channel]);
            high[channel] += bass * (x - high[channel]);
            x -= high[channel];
            if (fx.Saturation > 0) x = Math.Tanh(x * (1 + fx.Saturation * 4));
            if (fx.BitDepth < 16)
            {
                int scale = 1 << (fx.BitDepth - 1);
                x = Math.Round(x * scale) / scale;
            }
            if (fx.TremoloDepth > 0) x *= 1 - fx.TremoloDepth * .5 * (1 - Math.Cos(2 * Math.PI * fx.TremoloHz * frame / p.Rate));
            int d = idx % delay.Length;
            double echo = delay[d];
            delay[d] = x + echo * fx.DelayFeedback;
            double amount = fx.DelayMix;
            return x * (1 - amount) + echo * amount;
        }
    }
}
