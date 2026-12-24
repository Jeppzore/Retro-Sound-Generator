using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NightmaresSound.Core;

namespace NightmaresSound.App;

public sealed class SelectionWave : FrameworkElement
{
    const int Bin = 128;
    (float Low, float High)[] peaks = [];
    int count, left, right, anchor = -1, cursor = -1;
    AudioProject state = new();
    public event Action<int, int>? Selected;
    public event Action<int>? Seek;
    public event Action<int, int>? ViewChanged;
    public int Position { set { cursor = value; InvalidateVisual(); } }

    public static (float, float)[] Peaks(float[] samples)
    {
        var result = new (float, float)[(samples.Length + Bin * 2 - 1) / (Bin * 2)];
        for (int i = 0; i < result.Length; i++)
        {
            float low = 0, high = 0;
            for (int j = i * Bin * 2; j < Math.Min(samples.Length, (i + 1) * Bin * 2); j++)
            {
                low = Math.Min(low, samples[j]); high = Math.Max(high, samples[j]);
            }
            result[i] = (low, high);
        }
        return result;
    }

    public void Init(int frames, (float, float)[] bins)
    {
        count = frames;
        peaks = bins;
        left = 0; right = count;
        ViewChanged?.Invoke(left, right);
    }

    public void Display(AudioProject project)
    {
        state = project;
        if (state.Start >= right || state.End <= left) Zoom(0);
        InvalidateVisual();
    }

    public void Zoom(double factor)
    {
        if (count == 0) return;
        int width = factor == 0 ? count : Math.Clamp((int)((right - left) * factor), Math.Min(count, 4410), count);
        int center = (state.Start + state.End) / 2;
        left = Math.Clamp(center - width / 2, 0, count - width);
        right = left + width;
        ViewChanged?.Invoke(left, right);
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        int width = right - left;
        if (count == 0 || width == count) return;
        left = Math.Clamp(left - Math.Sign(e.Delta) * width / 5, 0, count - width);
        right = left + width;
        ViewChanged?.Invoke(left, right);
        InvalidateVisual();
        e.Handled = true;
    }

    double X(int frame) => (frame - left) * ActualWidth / (right - left);
    int Frame(MouseEventArgs e) => Math.Clamp(left + (int)Math.Round(e.GetPosition(this).X / ActualWidth * (right - left)), left, right);
    int drag;
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (count == 0) return;
        CaptureMouse();
        double x = e.GetPosition(this).X;
        drag = Frame(e);
        anchor = Math.Abs(X(state.Start) - x) < 6 ? state.End : Math.Abs(X(state.End) - x) < 6 ? state.Start : drag;
        InvalidateVisual();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        drag = Frame(e); InvalidateVisual();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        int end = Frame(e), start = anchor;
        ReleaseMouseCapture();
        if (start == end) { Seek?.Invoke(start); return; }
        if (start != end) Selected?.Invoke(Math.Min(start, end), Math.Max(start, end));
    }
    protected override void OnLostMouseCapture(MouseEventArgs e) { anchor = -1; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        Brush Ink(string name) => (Brush)FindResource(name + "Brush");
        dc.DrawRectangle(Ink("Input"), null, new Rect(RenderSize));
        if (count == 0 || ActualWidth <= 0) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        double a = X(anchor < 0 ? state.Start : Math.Min(anchor, drag)), b = X(anchor < 0 ? state.End : Math.Max(anchor, drag));
        dc.DrawRectangle(Ink("Selection"), null, new Rect(a, 0, b - a, ActualHeight));
        var on = new Pen(Ink("Output"), 1);
        var off = new Pen(Ink("Muted"), 1);
        double mid = ActualHeight * .5;
        // Scale in floating point before multiplying by x. Even a 90-second clip
        // can overflow an integer pixel-by-frame product at ordinary window sizes.
        double framesPerPixel = (right - left) / ActualWidth;
        for (int x = 0; x < ActualWidth; x++)
        {
            int from = (int)(left + x * framesPerPixel) / Bin;
            double end = Math.Min(right, left + (x + 1) * framesPerPixel);
            int to = Math.Min(peaks.Length, (int)Math.Ceiling(end / Bin));
            float low = 0, high = 0;
            for (int j = from; j < to; j++) { low = Math.Min(low, peaks[j].Low); high = Math.Max(high, peaks[j].High); }
            dc.DrawLine(x >= a && x < b ? on : off, new(x, mid - high * mid - .5), new(x, mid - low * mid + .5));
        }
        if (state.Enhancement is { } region)
            dc.DrawRectangle(Ink("Timbre"), null, new Rect(X(region.Start), ActualHeight - 4, X(region.End) - X(region.Start), 4));
        foreach (double x in new[] { a, b }) dc.DrawLine(new Pen(Ink("Timing"), 3), new(x, 0), new(x, ActualHeight));
        if (cursor >= 0) dc.DrawLine(new Pen(Ink("Text"), 2), new(X(cursor), 0), new(X(cursor), ActualHeight));
        dc.Pop();
    }
}
