using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NightmaresSound.Core;

namespace NightmaresSound.App;

public partial class ImportStudio
{
    Brush Ink(string key) => (Brush)FindResource(key + "Brush");
    void Heading(string label, string brush)
    {
        Inspector.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = Ink(brush), FontSize = 15, Margin = new(0, 8, 0, 6) });
    }
    static void Adjust(Panel panel, string label, double min, double max, double value, double step, Action<double> setter, double reset)
    {
        var row = new DockPanel { Margin = new(0, 2, 0, 2) };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            SmallChange = step,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(3, 0, 9, 0)
        };
        Semantic.SetConcept(slider, label switch
        {
            "Speed ×" or "Delay (s)" or "Offset (s)" or "Start (s)" or "Length (s)" => SoundConcept.Timing,
            "Output (dB)" or "Stereo pan" or "Level" or "Velocity" => SoundConcept.Output,
            "Pitch (semitones)" or "Pitch" or "MIDI pitch" or "Tuning" => SoundConcept.Pitch,
            _ => SoundConcept.Timbre
        });
        var number = new TextBox { Text = value.ToString("0.###"), Width = 62, VerticalContentAlignment = VerticalAlignment.Center };
        var button = new Button { Content = "↶", ToolTip = "Reset " + label, Padding = new(5, 1, 5, 1), Margin = new(4, 0, 0, 0) };
        AutomationProperties.SetName(slider, label); AutomationProperties.SetName(number, label); AutomationProperties.SetName(button, "Reset " + label);
        row.Children.Add(new TextBlock { Text = label, Width = label == "Strength" ? 65 : 118, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
        DockPanel.SetDock(number, Dock.Right); row.Children.Add(number); row.Children.Add(slider);
        panel.Children.Add(row);
        double applied = value;
        void Commit()
        {
            if (applied == slider.Value) return;
            applied = slider.Value; setter(applied);
        }
        slider.ValueChanged += (_, _) => { number.Text = slider.Value.ToString("0.###"); if (!slider.IsMouseCaptureWithin && Mouse.LeftButton != MouseButtonState.Pressed) Commit(); };
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Commit()), true);
        slider.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((_, _) => Commit()), true);
        slider.LostMouseCapture += (_, _) => Commit();
        void Submit()
        {
            if (double.TryParse(number.Text, out double v) && double.IsFinite(v)) slider.Value = Math.Clamp(v, min, max);
            number.Text = slider.Value.ToString("0.###"); Commit();
        }
        number.LostKeyboardFocus += (_, _) => Submit();
        number.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Submit(); e.Handled = true; } };
        button.Click += (_, _) => { slider.Value = reset; Commit(); };
    }
    void Knob(string name, double min, double max, double value, double step, Action<double> change, double reset = 0)
        => Adjust(Inspector, name, min, max, value, step, change, reset);

    void MixControls()
    {
        Heading("Pitch and playback", "Pitch");
        var link = new CheckBox { Content = "Link pitch to playback speed", IsChecked = state.Linked, Margin = new(0, 4, 0, 6) };
        link.Click += (_, _) => Change(state with { Linked = link.IsChecked == true, Pitch = 12 * Math.Log2(state.Speed) }, true);
        Inspector.Children.Add(link);
        Knob("Speed ×", .25, 4, state.Speed, .01, x => Change(state with { Speed = x, Pitch = state.Linked ? 12 * Math.Log2(x) : state.Pitch }, state.Linked), 1);
        Knob("Pitch (semitones)", -24, 24, state.Pitch, .1, x => Change(state with { Pitch = x, Speed = state.Linked ? Math.Pow(2, x / 12) : state.Speed }, state.Linked));
        Knob("Output (dB)", -60, 6, state.Gain, .5, x => Change(state with { Gain = x }));
        var f = state.Effects;
        void Fx(EffectSettings fx) => Change(state with { Effects = fx });
        Heading("Tone and texture", "Timbre");
        Knob("Brightness (Hz)", 40, 20000, f.LowPassHz, 10, x => Fx(state.Effects with { LowPassHz = x }), 20000);
        Knob("High-pass (Hz)", 0, 8000, f.HighPassHz, 10, x => Fx(state.Effects with { HighPassHz = x }));
        Knob("Saturation", 0, 1, f.Saturation, .01, x => Fx(state.Effects with { Saturation = x }));
        Knob("Bit depth", 4, 16, f.BitDepth, 1, x => Fx(state.Effects with { BitDepth = (int)x }), 16);
        Heading("Movement and echo", "Timing");
        Knob("Vibrato (Hz)", 0, 20, f.VibratoHz, .1, x => Fx(state.Effects with { VibratoHz = x }), 5);
        Knob("Vibrato depth", 0, 2, f.VibratoSemitones, .01, x => Fx(state.Effects with { VibratoSemitones = x }));
        Knob("Tremolo (Hz)", 0, 30, f.TremoloHz, .1, x => Fx(state.Effects with { TremoloHz = x }), 4);
        Knob("Tremolo depth", 0, 1, f.TremoloDepth, .01, x => Fx(state.Effects with { TremoloDepth = x }));
        Knob("Delay (s)", .01, 1, f.DelaySeconds, .01, x => Fx(state.Effects with { DelaySeconds = x }), .12);
        Knob("Echo mix", 0, .8, f.DelayMix, .01, x => Fx(state.Effects with { DelayMix = x }));
        Knob("Feedback", 0, .75, f.DelayFeedback, .01, x => Fx(state.Effects with { DelayFeedback = x }), .25);
    }
}
