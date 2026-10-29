using NightmaresSound.App;
using NightmaresSound.Core;
using Xunit;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace NightmaresSound.DesktopTests;

public sealed partial class DesktopTests
{
    [Theory]
    [InlineData(880, 520)]
    [InlineData(1320, 880)]
    public Task ResetButtonsAndMusicFitWindow(int width, int height) => OnUi(async () =>
    {
        var window = new MainWindow();
        var vm = (MainViewModel)window.DataContext;
        try
        {
            await vm.InitializeAsync();
            vm.SelectedProfile = SoundCatalog.Profiles.Single(p => p.Id == "music-soothing");
            vm.MusicTempoParameter.SliderValue = 90;
            vm.SimpleParameters[4].SliderValue = -12;
            await WaitForRender(vm);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(width - 28, height - 78));
            content.Arrange(new Rect(0, 0, width - 28, height - 78));
            content.UpdateLayout();
            var reset = Descendants<Button>(content).Single(b => ReferenceEquals(b.DataContext, vm.MusicTempoParameter));
            Assert.Equal(Visibility.Visible, reset.Visibility);
            Assert.True(reset.IsEnabled);
            Assert.Contains("80", AutomationProperties.GetName(reset));
            Assert.True(reset.ActualWidth >= 24);
            Assert.True(Descendants<BoundedSlider>(content).Single(s => ReferenceEquals(s.DataContext, vm.MusicTempoParameter)).ActualWidth >= 45);
            CaptureThemeElement(content, $"music-reset-{width}", window.Background);
            DependencyObject ancestor = reset;
            while (ancestor is not ScrollViewer) ancestor = System.Windows.Media.VisualTreeHelper.GetParent(ancestor);
            var editor = (ScrollViewer)ancestor;
            double rowTop = reset.TransformToAncestor(editor).Transform(new Point()).Y;
            editor.ScrollToVerticalOffset(editor.VerticalOffset + rowTop - 40);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            content.UpdateLayout();
            var visibleBounds = reset.TransformToAncestor(content).TransformBounds(new Rect(reset.RenderSize));
            Assert.InRange(visibleBounds.Left, 0, content.ActualWidth - reset.ActualWidth);
            Assert.InRange(visibleBounds.Top, 0, content.ActualHeight - reset.ActualHeight);
            CaptureThemeElement(content, $"music-controls-{width}", window.Background);
            reset.Command.Execute(null);
            content.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, reset.Visibility);
            Assert.False(vm.IsSynthesis);
            Assert.False(vm.IsInstrument);
            Assert.True(vm.IsMusic);
            await WaitForRender(vm);
        }
        finally { vm.Dispose(); window.Close(); }
    });

    [Fact]
    public Task ResetRestoresStartingValuesAndIsUndoableAcrossEditorTypes() => OnUi(async () =>
    {
        using var vm = new MainViewModel(new SilentPreview());
        await vm.InitializeAsync();
        var output = vm.SimpleParameters[4];
        Assert.Equal(-6, output.Value);
        Assert.False(output.IsChanged);
        output.Text = "-12";
        Assert.True(output.IsChanged);
        output.ResetCommand.Execute(null);
        Assert.Equal(-6, output.Value);
        Assert.False(output.IsChanged);
        vm.UndoCommand.Execute(null);
        Assert.Equal(-12, output.Value);
        vm.RedoCommand.Execute(null);
        Assert.Equal(-6, output.Value);

        foreach (var parameter in new[] { vm.Layers[0].Parameters[0], vm.EffectGroups[0].Parameters[0] })
        {
            double original = parameter.Value;
            parameter.SliderValue = original * .8;
            Assert.True(parameter.IsChanged);
            parameter.ResetCommand.Execute(null);
            Assert.Equal(original, parameter.Value);
        }
        vm.SelectedInstrument = InstrumentCatalog.Get("harp");
        var level = vm.InstrumentVoices[0].Parameters[0];
        level.SliderValue = .5;
        level.ResetCommand.Execute(null);
        Assert.Equal(1, level.Value);
        vm.SelectedProfile = SoundCatalog.Profiles.Single(p => p.Id == "music-soothing");
        vm.MusicTempoParameter.SliderValue = 100;
        Assert.Equal(19.2, vm.Current.DurationSeconds, 8);
        vm.MusicTempoParameter.ResetCommand.Execute(null);
        Assert.Equal(80, vm.MusicTempo);
        Assert.Equal(24, vm.Current.DurationSeconds);
        Assert.False(vm.SimpleParameters[0].IsEditable);
        await WaitForRender(vm);
    });

    [Fact]
    public Task SelectionAndOpeningReplaceBaselineButRandomizationDoesNot() => OnUi(async () =>
    {
        using var vm = new MainViewModel(new SilentPreview());
        await vm.InitializeAsync();
        vm.SimpleParameters[4].SliderValue = -12;
        vm.SelectedProfile = SoundCatalog.Profiles.Single(p => p.Id == "sword-swing");
        Assert.Equal(-6, vm.Current.OutputDb);
        Assert.False(vm.SimpleParameters[4].IsChanged);
        var loaded = SoundCatalog.Create("clink") with { OutputDb = -15, PitchSemitones = 3 };
        vm.LoadStartingRecipe(RecipeFile.Deserialize(RecipeFile.Serialize(loaded)));
        Assert.Equal(-15, vm.Current.OutputDb);
        vm.RandomizeCommand.Execute(null);
        Assert.Equal(-15, vm.Current.OutputDb);
        vm.SimpleParameters[1].ResetCommand.Execute(null);
        Assert.Equal(3, vm.Current.PitchSemitones);
        vm.SimpleParameters[4].SliderValue = -9;
        vm.SimpleParameters[4].ResetCommand.Execute(null);
        Assert.Equal(-15, vm.Current.OutputDb);
        await WaitForRender(vm);
    });

    [Fact]
    public Task OriginalValueOutsideNewBoundsDisablesResetWithoutClampingIt() => OnUi(async () =>
    {
        using var vm = new MainViewModel(new SilentPreview());
        await vm.InitializeAsync();
        var loaded = SoundCatalog.Create("instrument-harp") with { PitchSemitones = -30 };
        vm.LoadStartingRecipe(loaded);
        var pitch = vm.SimpleParameters[1];
        pitch.SliderValue = 0;
        vm.InstrumentVoices[0].Style = InstrumentStyle.Acoustic;
        Assert.True(pitch.IsChanged);
        Assert.False(pitch.CanReset);
        Assert.Contains("unavailable", pitch.ResetHelp);
        pitch.ResetCommand.Execute(null);
        Assert.Equal(0, pitch.Value);
        vm.InstrumentVoices[0].Style = InstrumentStyle.Retro;
        Assert.True(pitch.CanReset);
        pitch.ResetCommand.Execute(null);
        Assert.Equal(-30, pitch.Value);
        await WaitForRender(vm);
    });
}
