using System.Diagnostics;
using System.Runtime.InteropServices;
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
        if (!SystemAllowsMotion())
            return;
        elapsed.Start();
        timer.Start();
    }

    private void StopDrifting(object? sender, EventArgs e)
    {
        timer.Stop();
        elapsed.Stop();
    }

    private static bool SystemAllowsMotion()
    {
        if (OperatingSystem.IsMacOS())
        {
            var workspace = SendPointer(GetClass("NSWorkspace"), RegisterSelector("sharedWorkspace"));
            return workspace != IntPtr.Zero && SendBool(workspace, RegisterSelector("accessibilityDisplayShouldReduceMotion")) == 0;
        }

        const uint getClientAreaAnimation = 0x1042;
        return OperatingSystem.IsWindows() &&
            SystemParametersInfoW(getClientAreaAnimation, 0, out var enabled, 0) && enabled != 0;
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterSelector(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendPointer(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern byte SendBool(IntPtr receiver, IntPtr selector);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out int value, uint flags);
}
