namespace NightmaresSound.Core;

public sealed record MusicSettings
{
    public string CompositionId { get; init; } = "soothing";
    public int Key { get; init; } = 2;
    public int Tempo { get; init; } = 80;
}

public sealed record MusicPart(InstrumentVoiceSettings Voice, IReadOnlyList<InstrumentNote> Notes);

public static class MusicCatalog
{
    public static double CycleSeconds(MusicSettings settings) => 32 * 60.0 / settings.Tempo;
    public static double Duration(MusicSettings settings, bool loop) => loop ? CycleSeconds(settings)
        : Math.Max(CycleSeconds(settings), Parts(settings).Max(p => p.Notes.Max(n =>
            n.StartSeconds + n.GateSeconds + InstrumentCatalog.Get(p.Voice.Id).ReleaseSeconds)));

    public static void Validate(MusicSettings settings)
    {
        if (settings.CompositionId is not ("soothing" or "church") || settings.Key is < 0 or > 11 || settings.Tempo is < 72 or > 200)
            throw new InvalidDataException("Choose a supported composition, key, and tempo from 72–200 BPM.");
    }

    public static IReadOnlyList<MusicPart> Parts(MusicSettings settings)
    {
        Validate(settings);
        double beat = 60.0 / settings.Tempo;
        int[] scale = [0, 2, 3, 5, 7, 9, 10];
        int Pitch(int degree, int octave) => 12 * (octave + 1) + settings.Key
            + scale[((degree % 7) + 7) % 7] + 12 * (int)Math.Floor(degree / 7.0);
        InstrumentNote Note(double start, double gate, int degree, int octave, double velocity = .8)
            => new(start * beat, gate * beat, Pitch(degree, octave), velocity);
        MusicPart Part(string id, double level, double pan, List<InstrumentNote> notes)
            => new(new() { Id = id, Level = level, Pan = pan }, notes);
        // Modal eight-bar progression; the final dominant returns to the opening tonic.
        int[] roots = [0, 3, 5, 4, 0, 5, 3, 4];
        var lead = new List<InstrumentNote>();
        var harmony = new List<InstrumentNote>();
        var bass = new List<InstrumentNote>();
        if (settings.CompositionId == "soothing")
        {
            int[][] melody = [[4, 2], [3, 5], [5, 4], [2, 1], [7, 5, 4, 2], [5, 7, 6, 4], [3, 2], [1, 0]];
            for (int bar = 0; bar < 8; bar++)
            {
                for (int step = 0; step < 8; step++)
                    harmony.Add(Note(bar * 4 + step * .5, .45, roots[bar] + new[] { 0, 2, 4, 7, 4, 2, 4, 2 }[step], 3, step % 4 == 0 ? .8 : .6));
                bass.Add(Note(bar * 4, 1.8, roots[bar], 3, .7));
                bass.Add(Note(bar * 4 + 2, 1.5, roots[bar] + 4, 3, .5));
                for (int n = 0; n < melody[bar].Length; n++)
                {
                    double spacing = 4.0 / melody[bar].Length;
                    lead.Add(Note(bar * 4 + n * spacing, spacing * .85, melody[bar][n], 4));
                }
            }
            return [Part("harp", .65, -.3, harmony), Part("lute", .4, .25, bass), Part("recorder", .35, .1, lead)];
        }
        int[][] chant = [[0, 2], [3, 2], [5, 4], [2, 1], [4, 5, 7, 5], [6, 5], [3, 2], [1, 0]];
        for (int bar = 0; bar < 8; bar++)
        {
            bass.Add(Note(bar * 4, 3.9, roots[bar], 3, .65));
            foreach (int interval in new[] { 0, 4 }) harmony.Add(Note(bar * 4, 3.8, roots[bar] + interval, 4, .55));
            for (int n = 0; n < chant[bar].Length; n++)
            {
                double spacing = 4.0 / chant[bar].Length;
                lead.Add(Note(bar * 4 + n * spacing, spacing * .95, chant[bar][n], 5, .7));
            }
        }
        return [Part("organ", .45, -.2, harmony), Part("organ", .5, 0, bass), Part("organ", .4, .2, lead)];
    }
}
