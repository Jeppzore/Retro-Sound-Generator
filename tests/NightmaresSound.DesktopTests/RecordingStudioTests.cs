using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NightmaresSound.App;
using NightmaresSound.Core;
using Xunit;

namespace NightmaresSound.DesktopTests;

public sealed partial class DesktopTests
{
    [Fact]
    public Task LongRecordingRendersAcrossWindowSizesAndZoomLevels() => OnUi(() =>
    {
        int frames = Recording.MaxFrames;
        var wave = new SelectionWave();
        wave.Init(frames, new (float, float)[(frames + 127) / 128]);
        wave.Display(new AudioProject { Start = frames - Recording.Rate * 3, End = frames });
        foreach (double width in new[] { 811.5, 1200, 3840 })
        {
            foreach (double zoom in new[] { 0, .5, .01, 2 })
            {
                wave.Zoom(zoom);
                wave.Measure(new Size(width, 96));
                wave.Arrange(new Rect(0, 0, width, 96));
                wave.UpdateLayout();
                new RenderTargetBitmap((int)Math.Ceiling(width), 96, 96, 96, PixelFormats.Pbgra32).Render(wave);
            }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LocalRecordingImportRendersWaveformAndExportsFullRange() => OnUi(async () =>
    {
        // A local repro can be supplied without copying private audio into the test fixtures.
        string file = Environment.GetEnvironmentVariable("NIGHTMARES_IMPORT_TEST")
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/NightmaresSound.Core/Samples/harp-60.wav"));
        var recording = RecordingReader.Open(file, default);
        Assert.True(recording.Frames > 0);
        var window = new ImportStudio(file, false);
        try
        {
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var workspace = (DockPanel)window.FindName("Workspace");
            for (int i = 0; i < 500 && !workspace.IsEnabled; i++) await Task.Delay(20);
            Assert.True(workspace.IsEnabled);
            var content = (FrameworkElement)window.Content;
            foreach (int width in new[] { 1240, 872, 1920 })
            {
                content.Measure(new Size(width, 760));
                content.Arrange(new Rect(0, 0, width, 760));
                content.UpdateLayout();
                new RenderTargetBitmap(width, 760, 96, 96, PixelFormats.Pbgra32).Render(content);
                var wave = (SelectionWave)window.FindName("Wave");
                wave.Zoom(.5);
                wave.UpdateLayout();
                wave.Zoom(0);
                wave.UpdateLayout();
            }
        }
        finally { window.Close(); }
        var mix = ProjectRenderer.Render(recording, new AudioProject { End = recording.Frames });
        using var wav = new MemoryStream();
        WavExporter.Write(wav, mix);
        Assert.Equal(44 + recording.Frames * 4, wav.Length);
        Assert.True(mix.Pcm16.AsSpan().SequenceEqual(wav.GetBuffer().AsSpan(44, mix.Pcm16.Length)));
    });

    [Theory]
    [InlineData(1240, 760)]
    [InlineData(872, 442)]
    public Task PortableProjectLoadsInStudio(int width, int height) => OnUi(async () =>
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
        string path = Path.Combine(root, "artifacts/ui-checks");
        Directory.CreateDirectory(path);
        string file = Path.Combine(path, "test-import.nsproj");
        var src = RecordingReader.Open(Path.Combine(root, "src/NightmaresSound.Core/Samples/harp-60.wav"), default);
        var project = new AudioProject
        {
            End = src.Frames,
            Enhancement = AudioEnhancer.Analyze(src, 0, src.Frames),
            Strength = 55
        };
        ProjectFile.Save(file, src, project);
        var window = new ImportStudio(file, true);
        try
        {
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            for (int i = 0; i < 200 && !((DockPanel)window.FindName("Workspace")).IsEnabled; i++) await Task.Delay(20);
            Assert.True(((DockPanel)window.FindName("Workspace")).IsEnabled);
            var content = (FrameworkElement)window.Content;
            var undo = (Button)window.FindName("UndoButton");
            Assert.True(((Button)window.FindName("AfterButton")).IsEnabled);
            Assert.Equal(Visibility.Visible, ((StackPanel)window.FindName("EnhancementControls")).Visibility);
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
            Assert.True(((StackPanel)window.FindName("Inspector")).ActualWidth > 300);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(path, $"import-enhanced-{width}.png")); encoder.Save(output);
            ((Button)window.FindName("EnhanceButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && !undo.IsEnabled; i++) await Task.Delay(20);
            Assert.True(undo.IsEnabled);
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(undo.IsEnabled);
        }
        finally { window.Close(); File.Delete(file); }
    });
}
