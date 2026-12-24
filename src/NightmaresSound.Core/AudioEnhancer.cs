using System.Text.Json.Serialization;
using NAudio.Dsp;

namespace NightmaresSound.Core;

// Store measurements and corrections, never a second full recording. All times are source frames.
public sealed record Enhancement(int Start, int End, double ClarityDb, double BodyDb,
    double[] Noise, double[] LevelDb, int Clicks, int ClippedRuns, int Recommended)
{
    [JsonIgnore] public bool HasNoise => Noise.Any(v => v > 0);
    [JsonIgnore] public bool HasLeveling => LevelDb.Any(v => v != 0);
    [JsonIgnore] public bool HasChanges => HasNoise || HasLeveling || ClarityDb > 0 || BodyDb > 0 ||
        Clicks > 0 || ClippedRuns > 0;

    internal bool Valid(int frames) => Start >= 0 && Start < End && End <= frames &&
        ClarityDb is >= 0 and <= 4 && BodyDb is >= 0 and <= 3 &&
        Noise is { Length: AudioEnhancer.Bands } && Noise.All(v => v is >= 0 and <= 1) &&
        LevelDb != null && LevelDb.Length == AudioEnhancer.Sections(End - Start) &&
        LevelDb.All(v => v is >= -4 and <= 4) && Clicks >= 0 && ClippedRuns >= 0 &&
        Recommended is >= 0 and <= 100;
}

public static class AudioEnhancer
{
    const int Size = 1024, Hop = Size / 2, Section = Size * 8;
    internal const int Bands = 11;
    // Band edges in FFT bins (43 Hz per bin). Separate low rumble, body, presence and hiss.
    static readonly int[] Edges = [0, 2, 5, 10, 20, 40, 80, 120, 180, 256, 360, Hop + 1];
    static readonly float[] Window = Enumerable.Range(0, Size).Select(i => (float)Math.Sin(Math.PI * i / Size)).ToArray();
    internal static int Sections(int length) => (length + Section - 1) / Section;
    static double Db(double power) => 10 * Math.Log10(Math.Max(1e-14, power));
    static double Gain(double db) => Math.Pow(10, db / 20);

    // Link the two channels so attenuation never moves a sound across the stereo field.
    sealed class Spectrum
    {
        public readonly FftProcessor Fft = new(Size, FftWindowType.None);
        public readonly float[] Block = new float[Size];
        public readonly Complex[][] Bins = [new Complex[Hop + 1], new Complex[Hop + 1]];
        public readonly double[] Power = new double[Bands];

        public void Measure(Recording source, int pos, int start, int end, Enhancement? fix = null, double amount = 0)
        {
            Array.Clear(Power);
            for (int c = 0; c < 2; c++)
            {
                var bins = Bins[c];
                for (int j = 0; j < Size; j++)
                {
                    int frame = pos + j;
                    if (frame < start || frame >= end) { Block[j] = 0; continue; }
                    int i = frame * 2 + c;
                    float x = source.Stereo[i];
                    if (fix != null && (fix.Clicks > 0 || fix.ClippedRuns > 0))
                        x = Repair(source.Stereo, i, start, end, fix, amount);
                    Block[j] = x * Window[j];
                }
                Fft.RealForward(Block, bins);
                for (int b = 0; b < Bands; b++)
                    for (int k = Edges[b]; k < Edges[b + 1]; k++)
                        Power[b] += bins[k].X * bins[k].X + bins[k].Y * bins[k].Y;
            }
        }
    }

    public static Enhancement Analyze(Recording source, int start, int end,
        CancellationToken token = default, IProgress<string>? progress = null)
    {
        if (start < 0 || start >= end || end > source.Frames) throw new ArgumentOutOfRangeException(nameof(end));
        var spectrum = new Spectrum();
        int count = Sections(end - start);
        var levels = new double[count];
        var powers = Enumerable.Range(0, Bands).Select(_ => new double[count]).ToArray();
        int spikes = 0, clipped = 0;
        var samples = source.Stereo;
        for (int n = 0; n < count; n++)
        {
            token.ThrowIfCancellationRequested();
            if (n % 32 == 0) progress?.Report($"Analyzing recording… {100 * n / count}%");
            int first = start + n * Section, last = Math.Min(end, first + Section);
            int windows = 0;
            for (int pos = first; pos < last; pos += Size)
            {
                spectrum.Measure(source, pos, start, end);
                for (int b = 0; b < Bands; b++) powers[b][n] += spectrum.Power[b];
                windows++;
            }
            for (int b = 0; b < Bands; b++) powers[b][n] /= windows;
            double sum = 0;
            for (int i = first * 2; i < last * 2; i++)
            {
                double x = samples[i];
                sum += x * x;
                if (Spike(samples, i, start, end)) spikes++;
                if (i >= start * 2 + 2 && i < end * 2 - 4 && Math.Abs(x) >= .999 &&
                    Math.Abs(samples[i - 2]) < .999 && Math.Abs(x - samples[i + 2]) < .0001 &&
                    Math.Abs(x - samples[i + 4]) < .0001) clipped++;
            }
            levels[n] = Db(sum / (2 * (last - first)));
        }
        token.ThrowIfCancellationRequested();
        var order = Enumerable.Range(0, count).OrderBy(n => levels[n]).ToArray();
        double loud = levels[order[(int)((count - 1) * .9)]];
        var noise = new double[Bands];
        // A single strong onset followed by a long decay is common in effects and plucked notes.
        bool singleDecay = count >= 4 && levels[0] - levels[1] > 4 &&
            levels.Skip(2).Max() < levels[0] - 10;
        // Learn a floor from quiet, non-silent passages.
        var quiet = order.Where(n => levels[n] > -82 && levels[n] < loud - 12).Take(Math.Max(2, count / 5)).ToArray();
        if (quiet.Length >= 2 && count >= 5)
        {
            for (int b = 0; b < Bands; b++)
            {
                var floor = quiet.Select(n => powers[b][n]).Order().ToArray();
                double low = floor[floor.Length / 4], high = floor[3 * floor.Length / 4];
                if (low > 1e-12 && high < 3 * low) noise[b] = low;
            }
            // Reject narrow sustained tones and the fading tail of a single hit.
            if (noise.Count(v => v > 0) < 5 || noise.Skip(6).Sum() < noise.Sum() * .02)
                Array.Clear(noise);
        }

        // With no pauses, only treat a stable, low, broadband floor as hiss. Compare
        // power per bin so an isolated high note cannot qualify on its own.
        if (count >= 3 && !noise.Any(v => v > 0))
        {
            double min = double.MaxValue, max = 0;
            for (int b = 6; b < Bands; b++)
            {
                var band = powers[b].Order().ToArray();
                double floor = band[count / 4];
                double density = floor / (Edges[b + 1] - Edges[b]);
                if (band[3 * count / 4] > 2 * floor) { max = double.MaxValue; break; }
                min = Math.Min(min, density);
                max = Math.Max(max, density);
            }
            if (min > 1e-12 && max < min * 2.5 && Db(min * Size) < levels[order[^1]] - 12)
                for (int b = 0; b < Bands; b++)
                    noise[b] = min * (Edges[b + 1] - Edges[b]);
        }

        // Estimate tonal balance from active passages, excluding the noise floor.
        var energy = powers.Select((band, b) => band.Sum(p => Math.Max(0, p - 1.5 * noise[b]))).ToArray();
        double body = energy[1] + energy[2], mid = energy[3] + energy[4] + energy[5];
        double treble = energy[6] + energy[7] + energy[8];
        double clarity = 0, warmth = 0;
        if (loud > -65 && mid > 0 && end - start >= Size * 2 && !singleDecay)
        {
            // Don't boost empty bands or treat pure tones as damaged broadband audio.
            if (treble > mid * .0001 && treble < mid * .035 && body > mid * .02)
                clarity = Math.Clamp((-15 - Db(treble / mid)) * .32, 0, 4);
            if (body > mid * .0005 && body < mid * .08 && treble > mid * .01)
                warmth = Math.Clamp((-11 - Db(body / mid)) * .35, 0, 3);
        }

        var leveling = new double[count];
        // Smooth over neighboring 186 ms sections. Leave pauses, fades and short transients alone.
        if (count >= 6 && !singleDecay)
        {
            double threshold = Math.Max(-60, loud - 26);
            if (quiet.Length >= 2 && noise.Any(v => v > 0)) threshold = Math.Max(threshold, levels[quiet[0]] + 7);
            var active = levels.Where(v => v >= threshold).Order().ToArray();
            if (active.Length >= 5 && loud - active[active.Length / 5] > 8)
            {
                double target = (loud + active[active.Length / 5]) * .5;
                for (int n = 0; n < count; n++)
                {
                    double prev = levels[Math.Max(0, n - 1)], next = levels[Math.Min(count - 1, n + 1)];
                    if (levels[n] < threshold || Math.Min(Math.Abs(prev - levels[n]), Math.Abs(next - levels[n])) > 5) continue;
                    if (prev > levels[n] + 1 && next < levels[n] - 1) continue;
                    leveling[n] = Math.Clamp((target - levels[n]) * .38, -4, 4);
                }
            }
        }
        // One isolated click can be intentional (and stereo duplicates it).
        int clicks = spikes >= 3 ? spikes : 0;
        int suggested = noise.Any(v => v > 0) || clipped > 0 || clicks > 0 ? 65 :
            leveling.Any(v => v != 0) ? 55 : clarity + warmth > 0 ? 45 : 0;
        return new(start, end, clarity, warmth, noise, leveling, clicks, clipped, suggested);
    }

    static bool Spike(float[] x, int i, int start, int end)
    {
        if (i < start * 2 + 8 || i >= end * 2 - 8 || Math.Abs(x[i] - x[i - 2]) < .055f) return false;
        float delta = Math.Abs(x[i] - (x[i - 2] + x[i + 2]) * .5f);
        if (delta < .055f || delta < Math.Abs(x[i - 2] - x[i + 2]) * 4) return false;
        for (int j = 2; j <= 6; j += 2)
            if (delta < 7 * Math.Max(Math.Abs(x[i - j] - x[i - j - 2]), Math.Abs(x[i + j] - x[i + j + 2])))
                return false;
        return true;
    }

    static float Repair(float[] x, int i, int start, int end, Enhancement fix, double amount)
    {
        if (i < start * 2 + 2 || i >= end * 2 - 2) return x[i];
        double weight = 0;
        if (fix.Clicks > 0 && Spike(x, i, start, end)) weight = Math.Min(.98, amount * 1.35);
        // Soften the sharp shoulders of flat-topped peaks. Lost samples cannot be recovered.
        else if (fix.ClippedRuns > 0 && Math.Abs(x[i]) >= .999f &&
            (Math.Abs(x[i - 2] - x[i]) < .0001 || Math.Abs(x[i + 2] - x[i]) < .0001))
            weight = amount * .85;
        return (float)(x[i] + weight * ((x[i - 2] + x[i + 2]) * .5 - x[i]));
    }

    internal static IEnumerable<ReadOnlyMemory<float>> Process(Recording source, AudioProject project, CancellationToken token)
    {
        var fix = project.Enhancement!;
        double strength = project.Strength / 100.0;
        var spectrum = new Spectrum();
        var tail = new float[Hop * 2];
        var output = new float[Hop * 2];
        var gains = new double[Bands];
        var reduction = new double[Bands];
        for (int pos = project.Start - Hop; pos < project.End; pos += Hop)
        {
            token.ThrowIfCancellationRequested();
            spectrum.Measure(source, pos, project.Start, project.End, fix, strength);
            double section = Math.Clamp((pos + Hop - fix.Start) / (double)Section - .5, 0, fix.LevelDb.Length - 1);
            int index = (int)section;
            double level = double.Lerp(fix.LevelDb[index], fix.LevelDb[Math.Min(index + 1, fix.LevelDb.Length - 1)], section - index);
            for (int b = 0; b < Bands; b++)
            {
                // Quickly release attenuation on attacks, ease it back in during quiet passages.
                double ratio = fix.Noise[b] / Math.Max(1e-16, spectrum.Power[b]);
                double db = Math.Min(14, 11 * ratio);
                reduction[b] = double.Lerp(reduction[b], db, db < reduction[b] || pos < project.Start ? .95 : .22);
                double eq = b switch
                {
                    1 or 2 => fix.BodyDb,
                    3 => fix.BodyDb * .15,
                    5 => fix.ClarityDb * .4,
                    6 or 7 => fix.ClarityDb,
                    8 => fix.ClarityDb * .6,
                    _ => 0
                };
                gains[b] = Gain(strength * (1.5 * (level + eq * Math.Max(0, 1 - ratio * 2)) - reduction[b]));
            }
            for (int c = 0; c < 2; c++)
            {
                var bins = spectrum.Bins[c];
                for (int b = 0; b < Bands; b++)
                    for (int k = Edges[b]; k < Edges[b + 1]; k++)
                    {
                        double t = (k - Edges[b]) / (double)(Edges[b + 1] - Edges[b]) - .5;
                        int neighbor = Math.Clamp(b + Math.Sign(t), 0, Bands - 1);
                        float gain = (float)double.Lerp(gains[b], gains[neighbor], Math.Abs(t));
                        bins[k].X *= gain;
                        bins[k].Y *= gain;
                    }
                spectrum.Fft.RealInverse(bins, spectrum.Block);
                // Sine windows squared and overlapped by half a frame sum to unity.
                for (int j = 0; j < Hop; j++)
                {
                    int i = 2 * j + c;
                    output[i] = tail[i] + spectrum.Block[j] * Window[j];
                    tail[i] = spectrum.Block[j + Hop] * Window[j + Hop];
                }
            }
            if (pos >= project.Start) yield return output.AsMemory(0, 2 * Math.Min(Hop, project.End - pos));
        }
    }
}
