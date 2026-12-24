using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NightmaresSound.Core;

namespace NightmaresSound.App;

public partial class ImportStudio : Window
{
    const int Hz = Recording.Rate;
    readonly AudioPreview player = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly Stopwatch clock = new();
    readonly List<AudioProject> undo = [], redo = [];
    Recording source = null!;
    AudioProject state = new(), saved = new();
    string? projectPath;
    AudioProject? rendered;
    RenderedSound? preview;
    CancellationTokenSource? job;
    bool updating, closed;
    ComparisonLoop? comparison;
    int seek = -1, playOffset;

    public ImportStudio(string path, bool project)
    {
        InitializeComponent();
        Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width - 24));
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 24));
        updating = true;
        ((FrameworkElement)Content).SizeChanged += (_, args) =>
        {
            bool compact = args.NewSize.Height < 570;
            StudioName.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            Wave.Height = compact ? 36 : 96;
            WaveCard.Padding = compact ? new Thickness(8, 3, 8, 2) : new Thickness(12, 9, 12, 9);
            Header.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 0, 10);
        };
        Rate.ItemsSource = new[] { "44.1 kHz", "48 kHz" };
        Channels.ItemsSource = new[] { "Mono", "Stereo" };
        Wave.ViewChanged += (a, b) => ViewRange.Text = $"View  {a / (double)Hz:0.00} – {b / (double)Hz:0.00} s";
        Wave.Selected += SetSelection;
        Wave.Seek += frame =>
        {
            bool resume = clock.IsRunning;
            bool? compare = comparison?.After;
            Halt();
            seek = Math.Clamp(frame, state.Start, state.End - 1);
            Wave.Position = seek;
            Status.Text = $"Play from {seek / (double)Hz:0.000} s. Export still uses the selected range.";
            if (compare.HasValue) BeginComparison(compare.Value);
            else if (resume) Play(this, new RoutedEventArgs());
        };
        player.Stopped += error => Dispatcher.InvokeAsync(() => { Halt(); if (error != null) Status.Text = error; });
        Loaded += async (_, _) => await Work("Opening audio…", async token =>
        {
            var loaded = await Task.Run(() =>
            {
                Recording recording;
                AudioProject edit;
                if (project) (recording, edit) = ProjectFile.Open(path, (n, b) => RecordingReader.Decode(n, b, token), token);
                else { recording = RecordingReader.Open(path, token); edit = new() { End = recording.Frames }; }
                return (recording, edit, bins: SelectionWave.Peaks(recording.Stereo));
            }, token);
            token.ThrowIfCancellationRequested();
            source = loaded.recording;
            state = saved = loaded.edit;
            projectPath = project ? path : null;
            TitleText.Text = source.Name;
            Wave.Init(source.Frames, loaded.bins);
            Refresh();
            Status.Text = "Ready. Drag on the waveform to select an excerpt, or press F5 to listen.";
        });
        Closing += (_, e) =>
        {
            if (source != null && state != saved && MessageBox.Show(this, "Close without saving the latest changes?", "Recording studio",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            closed = true; job?.Cancel(); Halt(); player.Dispose();
        };
    }

    async Task Work(string message, Func<CancellationToken, Task> run)
    {
        if (job != null || closed) return;
        Halt();
        using var cts = job = new();
        Workspace.IsEnabled = false; CancelJob.IsEnabled = true; Status.Text = message;
        try { await run(cts.Token); }
        catch (Exception) when (cts.IsCancellationRequested) { Status.Text = "Cancelled. Previous edits retained."; }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            if (source == null && !closed)
            {
                MessageBox.Show(this, "Could not open this recording or project. Check the file and Windows media codecs.\n\n" + ex.Message,
                    "Import audio", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            job = null; CancelJob.IsEnabled = false;
            Workspace.IsEnabled = source != null;
            if (source == null && !closed) Close();
        }
    }

    void Halt()
    {
        timer.Stop(); clock.Reset(); Wave.Position = -1;
        player.Stop();
        comparison = null;
        MarkComparison();
    }
    void Cancel(object sender, RoutedEventArgs e) => job?.Cancel();
    void Stop(object sender, RoutedEventArgs e) { seek = -1; Halt(); }
    void ZoomIn(object sender, RoutedEventArgs e) => Wave.Zoom(.5);
    void ZoomOut(object sender, RoutedEventArgs e) => Wave.Zoom(2);
    void Whole(object sender, RoutedEventArgs e) { SetSelection(0, source.Frames); Wave.Zoom(0); }
    void SetRange(object sender, RoutedEventArgs e)
    {
        if (double.TryParse(From.Text, out var a) && double.TryParse(To.Text, out var b) && a >= 0 && b > a && b <= source.Frames / (double)Hz + .00001)
            SetSelection((int)Math.Round(a * Hz), Math.Min(source.Frames, (int)Math.Round(b * Hz)));
        else Status.Text = "Enter start and end times inside the recording.";
    }
    void SetSelection(int a, int b)
    {
        if (a >= b) return;
        var next = state.Range(a, b);
        bool outside = next.Enhancement != null && !next.Covered;
        Change(next, true);
        if (outside) Status.Text = "Enhancement paused outside the analyzed range. Click Enhance Audio to analyze this selection.";
    }

    void Change(AudioProject next, bool refresh = false)
    {
        if (updating || next == state || job != null) return;
        undo.Add(state);
        if (undo.Count > 100) undo.RemoveAt(0);
        redo.Clear();
        Apply(next, refresh);
    }
    void Apply(AudioProject next, bool refresh)
    {
        Halt(); seek = -1; rendered = null; preview = null;
        state = next;
        UndoButton.IsEnabled = undo.Count > 0;
        RedoButton.IsEnabled = redo.Count > 0;
        DurationText.Text = $"{state.Seconds / state.Speed:0.###} s  ·  16-bit";
        Status.Text = "Edited. Press F5 to preview.";
        if (refresh) Refresh();
    }
    void Undo(object sender, RoutedEventArgs e) => Restore(undo, redo);
    void Redo(object sender, RoutedEventArgs e) => Restore(redo, undo);
    void Restore(List<AudioProject> from, List<AudioProject> to)
    {
        if (from.Count == 0) return;
        to.Add(state); var next = from[^1]; from.RemoveAt(from.Count - 1); Apply(next, true);
    }
    void Refresh()
    {
        updating = true;
        try
        {
            UndoButton.IsEnabled = undo.Count > 0; RedoButton.IsEnabled = redo.Count > 0;
            From.Text = $"{state.Start / (double)Hz:0.######}"; To.Text = $"{state.End / (double)Hz:0.######}";
            Wave.Display(state);
            Loop.IsChecked = state.Loop; Normalize.IsChecked = state.Normalize;
            Rate.SelectedIndex = state.Rate == Hz ? 0 : 1; Channels.SelectedIndex = state.Channels - 1;
            DurationText.Text = $"{state.Seconds / state.Speed:0.###} s  ·  16-bit";
            ShowEnhancement();
            Inspector.Children.Clear();
            MixControls();
        }
        finally { updating = false; }
    }

    void OutputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) Change(state with { Rate = Rate.SelectedIndex == 0 ? Hz : 48000, Channels = Channels.SelectedIndex + 1 });
    }
    void ChangeOptions(object sender, RoutedEventArgs e) => Change(state with { Loop = Loop.IsChecked == true, Normalize = Normalize.IsChecked == true });
    void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { job?.Cancel(); Halt(); e.Handled = true; return; }
        if (job != null || source == null) return;
        if (e.Key == Key.F5) Play(this, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.S: Save(this, e); break;
                case Key.E: Export(this, e); break;
                case Key.Z: Undo(this, e); break;
                case Key.Y: Redo(this, e); break;
                default: return;
            }
        }
        else return;
        e.Handled = true;
    }

    async Task<RenderedSound> Render(CancellationToken token)
    {
        if (rendered == state && preview != null) return preview;
        var result = await Task.Run(() => ProjectRenderer.Render(source, state, token), token);
        token.ThrowIfCancellationRequested();
        rendered = state; preview = result; return result;
    }

    async void Play(object sender, RoutedEventArgs e) => await Work("Rendering selection…", async token => Start(await Render(token), state));
    async void ListenOriginal(object sender, RoutedEventArgs e) => await Work("Opening original…", async token =>
    {
        var original = new AudioProject { Start = state.Start, End = state.End, Loop = state.Loop };
        Start(await Task.Run(() => ProjectRenderer.Render(source, original, token), token), original);
    });
    AudioProject playing = new();
    void Tick(object? sender, EventArgs e)
    {
        int length = playing.End - playing.Start;
        long pos = playOffset + (long)(clock.Elapsed.TotalSeconds * Hz * playing.Speed);
        Wave.Position = playing.Start + (int)(playing.Loop ? pos % length : Math.Min(pos, length));
    }
    void Start(RenderedSound sound, AudioProject snapshot)
    {
        if (closed || job?.IsCancellationRequested == true) return;
        playing = snapshot;
        playOffset = seek >= snapshot.Start && seek < snapshot.End ? seek - snapshot.Start : 0;
        seek = -1;
        player.Play(sound, snapshot.Loop, Math.Min(sound.FrameCount - 1, (int)(playOffset * (double)snapshot.Rate / (Hz * snapshot.Speed))));
        timer.Tick -= Tick; timer.Tick += Tick; timer.Start(); clock.Restart();
        Status.Text = $"Playing · {sound.DurationSeconds:0.###} s" + (sound.WouldClip ? " · Clipping. Reduce output gain." : "");
    }
    async void Export(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "PCM WAV|*.wav", FileName = Path.GetFileNameWithoutExtension(source.Name) + "-mix.wav" };
        if (dialog.ShowDialog(this) != true) return;
        await Work("Rendering WAV…", async token =>
        {
            var clip = await Render(token);
            if (double.IsNegativeInfinity(clip.PeakDb) && MessageBox.Show(this, "The selected mix is silent. Export anyway?",
                "Silent selection", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) { Status.Text = "Export cancelled."; return; }
            await Task.Run(() => AtomicFile.Write(dialog.FileName, s => { WavExporter.Write(s, clip); token.ThrowIfCancellationRequested(); }), token);
            Status.Text = "Exported " + dialog.FileName + (clip.WouldClip ? " · Peak limited." : "");
        });
    }
    async void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Self-contained audio project|*.nsproj", FileName = projectPath ?? Path.GetFileNameWithoutExtension(source.Name) + ".nsproj" };
        if (dialog.ShowDialog(this) != true) return;
        await Work("Saving original audio and edits…", async token =>
        {
            await Task.Run(() => ProjectFile.Save(dialog.FileName, source, state, token), token);
            saved = state; projectPath = dialog.FileName;
            Status.Text = "Project saved, including original voices. " + dialog.FileName;
        });
    }

    IProgress<string> ProgressFor(CancellationToken token) => new Progress<string>(s => { if (job?.Token == token) Status.Text = s; });

    async void Enhance(object sender, RoutedEventArgs e)
    {
        Enhancement? result = null;
        await Work("Analyzing selection…", async token =>
        {
            var progress = ProgressFor(token);
            var analyzed = await Task.Run(() => AudioEnhancer.Analyze(source, state.Start, state.End, token, progress), token);
            token.ThrowIfCancellationRequested();
            result = analyzed;
        });
        if (result == null || closed) return;
        int cursor = seek;
        Change(state with { Enhancement = result, Strength = result.Recommended }, true);
        seek = cursor;
        Wave.Position = cursor;
        Status.Text = result.HasChanges
            ? "Enhancement ready. Compare Before and After, or press F5 to hear the full selection."
            : "No clear faults detected. The recording is unchanged.";
    }

    void ShowEnhancement()
    {
        StrengthPanel.Children.Clear();
        EnhancementControls.Visibility = state.Covered ? Visibility.Visible : Visibility.Collapsed;
        if (state.Enhancement is not { } fix || !state.Covered)
        {
            AnalysisStatus.Text = state.Enhancement == null
                ? "Checks for hiss, dull or thin tone, uneven volume, crackle and clipping."
                : "Outside the marked range. Enhancement is paused.";
            return;
        }

        var changes = new List<string>();
        if (fix.HasNoise) changes.Add("noise reduction");
        if (fix.ClarityDb > 0) changes.Add("clarity");
        if (fix.BodyDb > 0) changes.Add("body");
        if (fix.HasLeveling) changes.Add("leveling");
        if (fix.Clicks > 0) changes.Add("crackle reduction");
        if (fix.ClippedRuns > 0) changes.Add("clipped peak smoothing");
        AnalysisStatus.Text = changes.Count == 0 ? "No clear faults detected." : "Corrections · " + string.Join(", ", changes);
        StrengthPanel.IsEnabled = fix.HasChanges;
        Adjust(StrengthPanel, "Strength", 0, 100, state.Strength, 1, SetStrength, fix.Recommended);
        Suggestion.Text = $"Suggested {fix.Recommended}%   ·   0% bypasses corrections";
    }

    void SetStrength(double value)
    {
        bool? side = comparison?.After;
        int cursor = side.HasValue ? playing.Start : seek;
        Change(state with { Strength = (int)value });
        seek = cursor;
        Wave.Position = cursor;
        if (side.HasValue) BeginComparison(side.Value);
    }

    void Compare(object sender, RoutedEventArgs e)
    {
        bool after = sender == AfterButton;
        if (comparison == null) BeginComparison(after);
        else
        {
            comparison.After = after;
            MarkComparison();
        }
    }

    async void BeginComparison(bool after)
    {
        if (!state.Covered) return;
        int start = seek >= state.Start && seek < state.End ? seek : state.Start;
        int end = Math.Min(state.End, start + (int)(8 * Hz * state.Speed));
        var range = state.Range(start, end) with { Loop = true };
        await Work("Preparing comparison loop…", async token =>
        {
            var loop = await Task.Run(() =>
            {
                var before = ProjectRenderer.Render(source, range with { Strength = 0 }, token);
                var enhanced = ProjectRenderer.Render(source, range, token);
                return new ComparisonLoop(before, enhanced, after);
            }, token);
            token.ThrowIfCancellationRequested();
            player.Play(loop);
            comparison = loop;
            playing = range;
            playOffset = 0;
            timer.Tick -= Tick; timer.Tick += Tick; timer.Start(); clock.Restart();
            MarkComparison();
        });
    }

    void MarkComparison()
    {
        BeforeButton.BorderBrush = Ink(comparison?.After == false ? "Output" : "ControlBorder");
        AfterButton.BorderBrush = Ink(comparison?.After == true ? "Output" : "ControlBorder");
        if (comparison != null)
            Status.Text = $"Comparing · {(comparison.After ? "After" : "Before")} · {playing.Seconds:0.##} s loop at matched loudness. Stop or press Esc to finish.";
    }
}
