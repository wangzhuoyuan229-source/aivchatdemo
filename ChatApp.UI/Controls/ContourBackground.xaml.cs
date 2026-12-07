using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ChatApp.UI.Controls;

public partial class ContourBackground : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch elapsed = new();
    private readonly TranslateTransform upper = new();
    private readonly TranslateTransform lower = new();
    private Window? window;

    public ContourBackground()
    {
        AvaloniaXamlLoader.Load(this);
        var upperPath = this.FindControl<Avalonia.Controls.Shapes.Path>("UpperContours")!;
        var lowerPath = this.FindControl<Avalonia.Controls.Shapes.Path>("LowerContours")!;
        // Open contours generated with the endfield-ui skill's draw-contours.mjs.
        upperPath.Data = LoadContours("contour-a");
        lowerPath.Data = LoadContours("contour-b");
        upperPath.RenderTransform = upper;
        lowerPath.RenderTransform = lower;
        timer.Tick += (_, _) =>
        {
            if (!MotionPreferences.Allowed || window?.WindowState == WindowState.Minimized)
            {
                elapsed.Stop();
                timer.Interval = TimeSpan.FromMilliseconds(300);
                return;
            }
            timer.Interval = TimeSpan.FromMilliseconds(33);
            elapsed.Start();
            var seconds = elapsed.Elapsed.TotalSeconds;
            upper.X = 22 * Math.Sin(seconds * 2 * Math.PI / 54);
            upper.Y = 15 * Math.Sin(seconds * 2 * Math.PI / 71);
            lower.X = -16 * Math.Sin(seconds * 2 * Math.PI / 63);
            lower.Y = -13 * Math.Sin(seconds * 2 * Math.PI / 82);
        };
    }

    private static Geometry LoadContours(string name)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://ChatApp.UI/Assets/Contours/{name}.path"));
        using var text = new StreamReader(stream);
        return Geometry.Parse(text.ReadToEnd());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as Window;
        if (window is null)
            return;
        window.Activated += StartDrifting;
        window.Deactivated += StopDrifting;
        if (window.IsActive)
            StartDrifting(this, EventArgs.Empty);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopDrifting(this, EventArgs.Empty);
        if (window is not null)
        {
            window.Activated -= StartDrifting;
            window.Deactivated -= StopDrifting;
            window = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void StartDrifting(object? sender, EventArgs e)
    {
        timer.Interval = TimeSpan.FromMilliseconds(MotionPreferences.Allowed ? 33 : 300);
        timer.Start();
    }

    private void StopDrifting(object? sender, EventArgs e)
    {
        timer.Stop();
        elapsed.Stop();
    }

}
