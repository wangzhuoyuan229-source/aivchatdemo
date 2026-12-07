using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ChatApp.UI;

public partial class MainWindow
{
    private string currentPage = "ConversationListPage";
    private Vector listOffset;
    private int navigationVersion;
    private int? displayedConversation;
    private TextBlock? transitionTitle;
    private int? transitionConversation;
    private TextBlock? hiddenTitle;
    private TitlePosition? createdFrom;
    private bool navigating;
    private readonly Dictionary<int, ChatApp.Core.Lightweight.Conversation> deferredTitles = [];

    private sealed record TitlePosition(TextBlock Text, Point Position);
    private static readonly SplineEasing EnterEase = new() { X1 = 0.16, Y1 = 1, X2 = 0.3, Y2 = 1 };
    private static readonly SplineEasing WipeEase = new() { X1 = 0.7, Y1 = 0, X2 = 0.2, Y2 = 1 };

    private TitlePosition? CaptureTitle(Control? control, string? caption = null)
    {
        if (control is null || control.Bounds.Width <= 0 ||
            control.TranslatePoint(default, Field<Canvas>("TransitionOverlay")) is not { } position)
            return null;
        if (control is not TextBlock source)
            return new(new TextBlock { Text = caption, FontSize = 16, FontWeight = FontWeight.Bold, Foreground = Foreground, Width = control.Bounds.Width }, position);
        if (ReferenceEquals(source, readingGhost) && source.RenderTransform is MatrixTransform readingMatrix)
            position = new Point(readingMatrix.Matrix.M31, readingMatrix.Matrix.M32);
        return new(new TextBlock
        {
            Text = source.Text,
            FontFamily = source.FontFamily,
            FontSize = source.FontSize * (source.RenderTransform is MatrixTransform motion ? motion.Matrix.M11 : 1),
            FontWeight = source.FontWeight,
            Foreground = ReferenceEquals(source, readingGhost) || source.Name == "CompactTitle"
                ? source.Foreground
                : Field<TextBlock>("ConversationTitle").Foreground,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            Width = source.Bounds.Width
        }, position);
    }

    private void StopNavigationMotion()
    {
        navigationVersion++;
        navigating = false;
        Field<Canvas>("TransitionOverlay").Children.Clear();
        transitionTitle = null;
        transitionConversation = null;
        if (hiddenTitle != null)
            hiddenTitle.Opacity = 1;
        hiddenTitle = null;
        Field<Grid>("TranscriptSurface").Clip = null;
        foreach (var item in deferredTitles.Values)
            ApplyVisibleTitle(item);
        deferredTitles.Clear();
    }

    private void AnimateNavigation(string previous, string page, TitlePosition? oldTitle)
    {
        if (previous == page)
            return;
        var sequence = navigationVersion;
        var entering = previous == "ConversationListPage" && page == "ChatPage";
        var returning = previous == "ChatPage" && page == "ConversationListPage";
        var newChat = entering && createdFrom != null;
        var row = displayedConversation is int id && titleRows.TryGetValue(id, out var match) ? match : default;
        var from = entering ? oldTitle ?? createdFrom ?? CaptureTitle(row.Title) : oldTitle;
        createdFrom = null;
        if (previous == "ConversationListPage")
        {
            ResetSlide(Field<Grid>("ConversationListPage"));
            foreach (var child in Field<StackPanel>("ConversationItems").Children.Take(10))
                ResetSlide(child);
        }

        if (!entering && !returning)
        {
            FadeSlide(Field<Control>(page), page == "ConversationListPage" || previous == "MemoryPage" ? 120 : 160, 8);
            return;
        }

        var allowsMotion = MotionPreferences.Allowed;
        var body = Field<Grid>("TranscriptSurface");
        if (entering && allowsMotion)
            body.Clip = new RectangleGeometry(default);
        navigating = allowsMotion;
        if (returning)
            Field<ScrollViewer>("ConversationListScroll").Offset = listOffset;
        Dispatcher.UIThread.Post(() =>
        {
            if (sequence != navigationVersion)
                return;
            var target = entering ? Field<TextBlock>("ConversationTitle") : row.Title;
            if (returning)
            {
                Field<ScrollViewer>("ConversationListScroll").Offset = listOffset;
                row.Button?.Focus(NavigationMethod.Tab);
            }
            if (!allowsMotion || !MotionPreferences.Allowed)
            {
                StopNavigationMotion();
                return;
            }

            var overlay = Field<Canvas>("TransitionOverlay");
            var to = CaptureTitle(target);
            var origin = from?.Position ?? to?.Position ?? default;
            var destination = to?.Position ?? origin;
            var listViewport = Field<ScrollViewer>("ConversationListScroll").TranslatePoint(default, overlay);
            var canMove = from != null && to != null && (entering ||
                listViewport is { } top && destination.Y >= top.Y &&
                destination.Y < top.Y + Field<ScrollViewer>("ConversationListScroll").Bounds.Height);
            if (!entering && !canMove)
            {
                StopNavigationMotion();
                FadeSlide(Field<Grid>("ConversationListPage"), 120, 0);
                return;
            }

            var duration = entering ? newChat ? 260 : 320 : 220;
            var trace = new Avalonia.Controls.Shapes.Path();
            if (this.TryFindResource("Signal", ActualThemeVariant, out var signal))
                trace.Fill = signal as IBrush;
            var bodySize = body.Bounds.Size;
            var bodyOrigin = body.TranslatePoint(default, overlay) ?? default;
            if (entering)
                overlay.Children.Add(trace);
            if (canMove && target != null)
            {
                var ghost = from!.Text;
                if (newChat)
                    ghost.Text = target.Text;
                ghost.Width = Math.Max(from.Text.Width, target.Bounds.Width);
                ghost.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute);
                transitionTitle = ghost;
                transitionConversation = displayedConversation;
                overlay.Children.Add(ghost);
                hiddenTitle = target;
                target.Opacity = 0;
            }

            var commandBarHeight = Field<Border>("AppCommandBar").Bounds.Height;
            var titleInk = Field<TextBlock>("ConversationTitle").Foreground;
            var clock = Stopwatch.StartNew();
            void Frame(TimeSpan _)
            {
                if (sequence != navigationVersion)
                    return;
                var elapsed = clock.Elapsed.TotalMilliseconds;
                if (elapsed >= duration || !MotionPreferences.Allowed)
                {
                    overlay.Children.Remove(trace);
                    StopNavigationMotion();
                    return;
                }
                if (transitionTitle != null)
                {
                    var t = Ease(elapsed / (entering ? newChat ? 220 : 280 : 220));
                    var position = origin + (destination - origin) * t;
                    var font = from!.Text.FontSize;
                    var scale = 1 + (target!.FontSize / font - 1) * t;
                    if (newChat && target.Text is { Length: > 0 } time)
                        transitionTitle.Text = time[..Math.Clamp((int)(time.Length * elapsed / 160) + 1, 1, time.Length)];
                    if (returning && position.Y >= commandBarHeight)
                        transitionTitle.Foreground = titleInk;
                    transitionTitle.RenderTransform = new MatrixTransform(Matrix.CreateScale(scale, scale) *
                        Matrix.CreateTranslation(position.X, position.Y));
                }
                if (entering)
                {
                    var delay = newChat ? 25 : 70;
                    var progress = WipeEase.Ease(Math.Clamp((elapsed - delay) / (duration - delay), 0, 1));
                    var x = progress * (bodySize.Width + 30);
                    var bottom = Math.Max(0, x - 30);
                    body.Clip = Polygon(new(0, 0), new(x, 0), new(bottom, bodySize.Height), new(0, bodySize.Height));
                    var y = bodyOrigin.Y;
                    var right = bodyOrigin.X + x;
                    var lower = bodyOrigin.X + bottom;
                    trace.Opacity = progress == 0 ? 0 : Math.Min(1, (1 - progress) * 12);
                    trace.Data = Polygon(new(right - 3, y), new(right, y), new(lower, y + bodySize.Height), new(lower - 3, y + bodySize.Height));
                }
                RequestAnimationFrame(Frame);
            }
            Frame(default);
        }, DispatcherPriority.Loaded);
    }

    private static StreamGeometry Polygon(Point a, Point b, Point c, Point d)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(a, true);
        context.LineTo(b);
        context.LineTo(c);
        context.LineTo(d);
        context.EndFigure(true);
        return geometry;
    }

    private static double Ease(double t) => EnterEase.Ease(Math.Clamp(t, 0, 1));

    private void PlayStartupMotion()
    {
        FadeSlide(Field<Controls.ContourBackground>("Contours"), 420, 0);
        if (!MotionPreferences.Allowed)
            return;
        var rows = Field<StackPanel>("ConversationItems").Children.Where(child => child is Grid or Button).Take(5);
        foreach (var (row, index) in rows.Select((row, index) => (row, index)))
        {
            FadeSlide(row, 200 + index * 38, 4 + index, startOpacity: 0.4);
        }
    }

    private static void AddPressFeedback(Window window)
    {
        window.AddHandler(InputElement.PointerReleasedEvent, (_, args) =>
        {
            if (args.InitialPressMouseButton != MouseButton.Left || args.Source is not Visual source)
                return;
            var control = source.GetSelfAndVisualAncestors().OfType<Control>()
                .FirstOrDefault(candidate => candidate is Button or CheckBox);
            if (control is { IsEnabled: true, IsEffectivelyVisible: true })
                FadeSlide(control, 100, 0, startOpacity: 0.88);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void ResetSlide(Control control)
    {
        control.RenderTransform = null;
        control.Opacity = 1;
    }

    private static void FadeSlide(Control control, int duration, double y, double x = 0, double startOpacity = 0.65, Action? completed = null, double endOpacity = 1)
    {
        if (!MotionPreferences.Allowed || TopLevel.GetTopLevel(control) is not { } top)
        {
            completed?.Invoke();
            return;
        }
        var slide = new TranslateTransform { X = x, Y = y };
        control.RenderTransform = slide;
        control.Opacity = startOpacity;
        var clock = Stopwatch.StartNew();
        void Frame(TimeSpan _)
        {
            if (control.RenderTransform != slide)
                return;
            if (!control.IsEffectivelyVisible || !MotionPreferences.Allowed || clock.Elapsed.TotalMilliseconds >= duration)
            {
                ResetSlide(control);
                completed?.Invoke();
                return;
            }
            var progress = clock.Elapsed.TotalMilliseconds / duration;
            var t = endOpacity < startOpacity ? WipeEase.Ease(progress) : Ease(progress);
            slide.X = x * (1 - t);
            slide.Y = y * (1 - t);
            control.Opacity = startOpacity + (endOpacity - startOpacity) * t;
            top.RequestAnimationFrame(Frame);
        }
        top.RequestAnimationFrame(Frame);
    }
}
