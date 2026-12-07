using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace ChatApp.UI;

public partial class MainWindow
{
    private readonly TranslateTransform headerShift = new();
    private readonly MatrixTransform readingTransform = new();
    private TextBlock? readingGhost;
    private double readingProgress;
    private int readingMotionVersion;
    private bool readingEntrance;
    private bool readingFrameQueued;
    private bool shortTailCollapsed;
    private bool readingInput;
    private long readingInputAt;

    private static double RemainingScroll(ScrollViewer scroll) =>
        Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);

    private double ScrollReadingProgress() => transcriptScroll is { } scroll
        ? Math.Clamp(scroll.Offset.Y / ReadingHeaderHeight, 0, 1)
        : 0;

    private void QueueReadingHeaderUpdate()
    {
        if (readingFrameQueued || currentPage != "ChatPage" || lifetime.IsCancellationRequested)
            return;
        readingFrameQueued = true;
        RequestAnimationFrame(_ =>
        {
            readingFrameQueued = false;
            if (currentPage != "ChatPage" || readingEntrance || lifetime.IsCancellationRequested)
                return;
            var progress = ScrollReadingProgress();
            if (progress == 0)
                shortTailCollapsed = false;
            else if (shortTailCollapsed && transcriptScroll is { } scroll &&
                scroll.Offset.Y < RemainingScroll(scroll) - 0.5)
                shortTailCollapsed = false;

            if (readingInput && Environment.TickCount64 - readingInputAt >= 100)
            {
                readingInput = false;
                if (transcriptScroll is { } viewer && progress is > 0 and < 1 &&
                    viewer.Offset.Y >= RemainingScroll(viewer) - 0.5 && !shortTailCollapsed)
                {
                    shortTailCollapsed = true;
                    AnimateReadingProgress(1, 160);
                    return;
                }
            }
            if (readingInput)
                QueueReadingHeaderUpdate();
            PaintReadingHeader(shortTailCollapsed ? 1 : progress);
        });
    }

    private void ReadingWheelChanged(object? sender, PointerWheelEventArgs e) => TakeOverReadingMotion();

    private void TakeOverReadingMotion()
    {
        if (currentPage != "ChatPage")
            return;
        if (readingInput)
        {
            readingInputAt = Environment.TickCount64;
            return;
        }
        var interrupting = readingEntrance || shortTailCollapsed;
        if (navigating)
            StopNavigationMotion();
        StopReadingMotion();
        readingInput = true;
        readingInputAt = Environment.TickCount64;
        if (interrupting && Math.Abs(readingProgress - ScrollReadingProgress()) > 0.01)
            AnimateReadingProgress(ScrollReadingProgress(), 100, followScroll: true);
        QueueReadingHeaderUpdate();
    }

    private void StopReadingMotion()
    {
        readingMotionVersion++;
        readingEntrance = false;
        readingInput = false;
    }

    private void BeginReadingEntrance()
    {
        shortTailCollapsed = false;
        if (transcriptReadOnly || transcriptRows.Count == 0)
            return;
        readingEntrance = true;
        var version = ++readingMotionVersion;
        var wait = Stopwatch.StartNew();
        void Frame(TimeSpan _)
        {
            if (version != readingMotionVersion || currentPage != "ChatPage")
                return;
            if (wait.ElapsedMilliseconds >= 1500)
            {
                readingEntrance = false;
                QueueReadingHeaderUpdate();
                return;
            }
            if (transcriptScroll is not { Viewport.Height: > 0 } viewer)
            {
                RequestAnimationFrame(Frame);
                return;
            }
            var range = RemainingScroll(viewer);
            if (range <= 0.5)
            {
                readingEntrance = false;
                return;
            }
            if (!MotionPreferences.Allowed)
            {
                shortTailCollapsed = range < ReadingHeaderHeight;
                readingEntrance = false;
                PaintReadingHeader(1);
                return;
            }
            // The title lands and the yellow reveal finishes before the pause.
            if (navigating || !NearBottom(viewer) || wait.ElapsedMilliseconds < 580)
            {
                RequestAnimationFrame(Frame);
                return;
            }
            shortTailCollapsed = range < ReadingHeaderHeight;
            AnimateReadingProgress(1, 380);
        }
        RequestAnimationFrame(Frame);
    }

    private void AnimateReadingProgress(double target, int milliseconds, bool followScroll = false)
    {
        readingEntrance = true;
        var version = ++readingMotionVersion;
        var start = readingProgress;
        var clock = Stopwatch.StartNew();
        void Frame(TimeSpan _)
        {
            if (version != readingMotionVersion || currentPage != "ChatPage")
                return;
            var destination = followScroll ? ScrollReadingProgress() : target;
            var progress = MotionPreferences.Allowed ? Math.Min(1, clock.Elapsed.TotalMilliseconds / milliseconds) : 1;
            PaintReadingHeader(start + (destination - start) * Ease(progress));
            if (progress < 1)
                RequestAnimationFrame(Frame);
            else
            {
                readingEntrance = false;
                QueueReadingHeaderUpdate();
            }
        }
        Frame(default);
    }

    private TextBlock ReadingTitleForReturn() => readingGhost is { IsVisible: true } ghost ? ghost :
        Field<TextBlock>(readingProgress >= 1 ? "CompactTitle" : "ConversationTitle");

    private void UpdateReadingWidth()
    {
        UpdateUserMessageWidths();
        QueueReadingHeaderUpdate();
    }

    private void PaintReadingHeader(double progress)
    {
        if (!MotionPreferences.Allowed)
            progress = progress >= 0.5 ? 1 : 0;
        readingProgress = progress;
        var active = currentPage == "ChatPage";
        var expanded = progress <= 0;
        var collapsed = progress >= 1;
        var header = Field<Border>("ReadingHeader");
        var title = Field<TextBlock>("ConversationTitle");
        var compact = Field<TextBlock>("CompactTitle");
        var overlay = Field<Canvas>("ReadingOverlay");
        header.RenderTransform ??= headerShift;
        headerShift.Y = -ReadingHeaderHeight * progress;
        header.IsHitTestVisible = active && !collapsed;
        Field<WrapPanel>("ChatActions").IsVisible = active && !transcriptReadOnly && progress < 0.74;
        Field<TextBlock>("BrandTitle").Opacity = active ? Math.Max(0, 1 - 2 * progress) : 1;

        var narrow = ClientSize.Width < 735;
        var actionsVisible = active && !transcriptReadOnly && progress >= 0.74;
        Field<StackPanel>("CompactActions").IsVisible = actionsVisible && !narrow;
        var more = Field<Button>("CompactMore");
        if (more.IsVisible && (!actionsVisible || !narrow))
            more.Flyout?.Hide();
        more.IsVisible = actionsVisible && narrow;
        var archive = Field<TextBlock>("ChatLabel");
        archive.Opacity = 1 - progress;
        Field<TextBlock>("ConversationTime").Opacity = 1 - progress;
        compact.Text = transcriptReadOnly ? $"{title.Text}  ·  仅供查看" : title.Text;

        if (!active || expanded || collapsed || !MotionPreferences.Allowed ||
            title.TranslatePoint(default, overlay) is not { } from)
        {
            compact.IsVisible = active && collapsed;
            compact.Opacity = 1;
            if (readingGhost != null)
                readingGhost.IsVisible = false;
            if (!ReferenceEquals(hiddenTitle, title))
                title.Opacity = 1;
            return;
        }

        // Keep the destination measured while the window-level title crosses the header clip.
        compact.IsVisible = true;
        compact.Opacity = 0;
        if (compact.TranslatePoint(default, overlay) is not { } destination || compact.Bounds.Width <= 0)
        {
            QueueReadingHeaderUpdate();
            return;
        }
        if (readingGhost is null)
        {
            readingGhost = new TextBlock
            {
                MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
                RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute),
                RenderTransform = readingTransform
            };
            overlay.Children.Add(readingGhost);
        }
        var start = new Point(from.X, from.Y - headerShift.Y);
        var position = start + (destination - start) * progress;
        var scale = 1 + (compact.FontSize / title.FontSize - 1) * progress;
        readingGhost.Text = title.Text;
        readingGhost.FontFamily = title.FontFamily;
        readingGhost.FontWeight = title.FontWeight;
        readingGhost.FontSize = title.FontSize;
        readingGhost.Foreground = position.Y < destination.Y + 18 ? compact.Foreground : title.Foreground;
        readingGhost.Width = title.Bounds.Width + (compact.Bounds.Width / scale - title.Bounds.Width) * progress;
        readingTransform.Matrix = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(position.X, position.Y);
        readingGhost.IsVisible = true;
        title.Opacity = 0;
    }
}
