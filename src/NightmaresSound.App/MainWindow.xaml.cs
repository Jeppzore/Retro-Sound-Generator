using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace NightmaresSound.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel viewModel = new();
    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width - 24));
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 24));
        DataContext = viewModel;
        Loaded += async (_, _) => await viewModel.InitializeAsync();
        PreviewMouseDown += (_, args) => { if (FindSlider(args.OriginalSource as DependencyObject) is not null) viewModel.BeginGesture(); };
        PreviewMouseUp += (_, _) => viewModel.EndGesture();
        AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, args) =>
        {
            if (FindSlider(args.OriginalSource as DependencyObject) is not null) viewModel.BeginGesture();
        }), handledEventsToo: true);
        AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, args) =>
        {
            if (FindSlider(args.OriginalSource as DependencyObject) is not null) viewModel.EndGesture();
        }), handledEventsToo: true);
        AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler((_, args) =>
        {
            if (FindSlider(args.OriginalSource as DependencyObject) is not null) viewModel.EndGesture();
        }), handledEventsToo: true);
        PreviewLostKeyboardFocus += (_, args) =>
        {
            if (FindSlider(args.OldFocus as DependencyObject) is not null) viewModel.EndGesture();
        };
        PreviewKeyDown += (_, args) =>
        {
            if (FindSlider(args.OriginalSource as DependencyObject) is not null && IsSliderKey(args.Key)) viewModel.BeginGesture();
            if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); args.Handled = true; }
        };
        PreviewKeyUp += (_, args) => { if (IsSliderKey(args.Key)) viewModel.EndGesture(); };
        Deactivated += (_, _) => viewModel.EndGesture();
        Closed += (_, _) => viewModel.Dispose();
    }

    private static bool IsSliderKey(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End;
    private void ImportAudio(object sender, RoutedEventArgs e) => OpenStudio(false);
    private void OpenAudioProject(object sender, RoutedEventArgs e) => OpenStudio(true);
    private void OpenStudio(bool project)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = project ? "Audio project|*.nsproj" : "Audio recordings|*.mp3;*.m4a;*.wav"
        };
        if (dialog.ShowDialog(this) != true) return;
        if (viewModel.StopCommand.CanExecute(null)) viewModel.StopCommand.Execute(null);
        new ImportStudio(dialog.FileName, project) { Owner = this }.ShowDialog();
    }
    private static Slider? FindSlider(DependencyObject? node)
    {
        while (node is Visual)
        {
            if (node is Slider slider) return slider;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }
}
