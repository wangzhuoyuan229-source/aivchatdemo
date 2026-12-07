using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Threading;
using ChatApp.Core.Lightweight;

namespace ChatApp.UI;

public partial class MainWindow
{
    private readonly ObservableCollection<MessageRow> transcriptRows = [];
    private ScrollViewer? transcriptScroll;
    private int? transcriptId;
    private bool transcriptReadOnly;
    private Border? previewEntry;
    private bool followPreview;
    private int scrollRevision;
    private const double ReadingHeaderHeight = 110;

    private sealed record MessageRow(StoredMessage? Message, int? EditReply, bool ReplyActions, Border? Preview = null, int ConversationId = 0, bool First = false);

    private void InitializeTranscript()
    {
        var transcript = Field<ItemsControl>("Transcript");
        var header = Field<Border>("ReadingHeader");
        header.Height = ReadingHeaderHeight;
        header.PointerWheelChanged += (_, args) =>
        {
            if (transcriptScroll is not { } scroll || args.Delta.Y == 0)
                return;
            TakeOverReadingMotion();
            // The header is a sibling of the scroll viewer and covers its top edge.
            scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(
                scroll.Offset.Y - args.Delta.Y * 48, 0, RemainingScroll(scroll)));
            args.Handled = true;
        };
        transcript.TemplateApplied += (_, args) =>
        {
            if (transcriptScroll != null)
            {
                transcriptScroll.ScrollChanged -= TranscriptScrolled;
                transcriptScroll.RemoveHandler(PointerWheelChangedEvent, ReadingWheelChanged);
            }
            transcriptScroll = args.NameScope.Find<ScrollViewer>("TranscriptScroll");
            if (transcriptScroll != null)
            {
                transcriptScroll.ScrollChanged += TranscriptScrolled;
                transcriptScroll.AddHandler(PointerWheelChangedEvent, ReadingWheelChanged,
                    RoutingStrategies.Tunnel, handledEventsToo: true);
            }
        };
        transcript.ItemsSource = transcriptRows;
        transcript.ItemTemplate = new FuncDataTemplate<MessageRow>((row, _) =>
        {
            if (row is null)
                return null;
            var message = row.Preview ?? CreateMessage(row.ConversationId, row);
            return row.First
                ? new Border { Padding = new Thickness(0, ReadingHeaderHeight + 8, 0, 0), Child = message }
                : message;
        });
        Field<Grid>("ChatBody").SizeChanged += (_, _) => UpdateReadingWidth();
        transcript.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Space)
                TakeOverReadingMotion();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        transcript.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (args.Pointer.Type == PointerType.Touch || args.Source is Visual source &&
                source.GetSelfAndVisualAncestors().Any(node => node is ScrollBar))
                TakeOverReadingMotion();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private static bool NearBottom(ScrollViewer scroll) =>
        scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y <= 24;

    private void ScrollToLatest()
    {
        if (transcriptRows.Count == 0 || currentPage != "ChatPage")
            return;
        var transcript = Field<ItemsControl>("Transcript");
        var last = transcriptRows.Count - 1;
        if (transcript.ContainerFromIndex(last) is null)
            transcript.ScrollIntoView(last);
        transcriptScroll?.ScrollToEnd();
    }

    private void TranscriptScrolled(object? sender, ScrollChangedEventArgs change)
    {
        if (sender is not ScrollViewer scroll)
            return;
        if (readingInput && change.OffsetDelta.Y != 0 && change.ExtentDelta.Y == 0 && change.ViewportDelta.Y == 0)
            readingInputAt = Environment.TickCount64;
        QueueReadingHeaderUpdate();
        if (change.ViewportDelta.X != 0)
            UpdateUserMessageWidths();
        if (previewEntry is null)
            return;
        var layoutChanged = change.ExtentDelta.Y != 0 || change.ViewportDelta.Y != 0;
        if (change.OffsetDelta.Y < 0 && !NearBottom(scroll))
            followPreview = false;
        else if (layoutChanged && followPreview)
            scroll.ScrollToEnd();
        else if (change.OffsetDelta.Y != 0 && (!layoutChanged || NearBottom(scroll)))
        {
            followPreview = NearBottom(scroll);
            // Stop estimating the height of an offscreen live response until it is needed.
            if (followPreview)
                Dispatcher.UIThread.Post(ScrollToLatest, DispatcherPriority.Loaded);
        }
    }

    private void RefreshTranscript(int id, bool readOnly = false) =>
        RenderTranscript(id, readOnly, keepPreview: false);

    private void RenderTranscript(int id, bool readOnly, bool keepPreview, bool fromList = false)
    {
        var transcript = Field<ItemsControl>("Transcript");
        var scroll = transcriptScroll;
        var newPage = transcriptId != id || transcriptReadOnly != readOnly;
        var resetPosition = newPage || fromList;
        var follow = resetPosition ? !readOnly : scroll is null || NearBottom(scroll);
        var (anchorId, anchorY) = !resetPosition && !follow && scroll is not null
            ? VisibleMessageAnchor(transcript, scroll)
            : (null, 0);
        var messages = store!.ReadMessages(id, includeArchive: true);
        var preservePreview = keepPreview && !newPage && !readOnly && previewEntry is not null &&
            messages.SequenceEqual(transcriptRows.Take(transcriptRows.Count - 1).Select(row => row.Message));
        if (preservePreview)
        {
            if (fromList)
            {
                var reopenRevision = ++scrollRevision;
                Dispatcher.UIThread.Post(() =>
                {
                    if (scrollRevision == reopenRevision && transcriptId == id)
                        ScrollToLatest();
                }, DispatcherPriority.Loaded);
            }
            return;
        }
        if (newPage)
        {
            transcriptRows.Clear();
            transcriptId = id;
            transcriptReadOnly = readOnly;
        }
        else if (previewEntry is not null)
            transcriptRows.RemoveAt(transcriptRows.Count - 1);
        previewEntry = null;
        Field<TextBlock>("EmptyChat").IsVisible = messages.Count == 0;

        var lastPair = messages.Count >= 2 && messages[^1].IsAssistant && !messages[^2].IsAssistant && !messages[^2].Archived;
        for (var index = 0; index < messages.Count; index++)
        {
            var item = messages[index];
            int? editReply = !readOnly && lastPair && index == messages.Count - 2 ? messages[^1].Id : null;
            var replyActions = !readOnly && index == messages.Count - 1 && item.IsAssistant && !item.Archived;
            if (index < transcriptRows.Count)
            {
                var previous = transcriptRows[index];
                if (previous.Message == item && previous.EditReply == editReply && previous.ReplyActions == replyActions)
                    continue;
                transcriptRows[index] = new(item, editReply, replyActions, ConversationId: id, First: index == 0);
            }
            else
                transcriptRows.Add(new(item, editReply, replyActions, ConversationId: id, First: index == 0));
        }
        while (transcriptRows.Count > messages.Count)
            transcriptRows.RemoveAt(transcriptRows.Count - 1);

        var revision = ++scrollRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != scrollRevision || currentPage != "ChatPage" || transcriptScroll is not { } viewer)
                return;
            if (follow)
                ScrollToLatest();
            else if (resetPosition)
                viewer.ScrollToHome();
            else if (anchorId is int anchor)
            {
                var index = 0;
                while (index < messages.Count && messages[index].Id != anchor)
                    index++;
                if (index < messages.Count && transcript.ContainerFromIndex(index)?.TranslatePoint(default, viewer) is { } point &&
                    Math.Abs(point.Y - anchorY) > 1)
                    viewer.Offset = new Vector(viewer.Offset.X, Math.Max(0, viewer.Offset.Y + point.Y - anchorY));
            }
            QueueReadingHeaderUpdate();
        }, DispatcherPriority.Loaded);
    }

    private (int? Id, double Y) VisibleMessageAnchor(ItemsControl transcript, ScrollViewer viewer)
    {
        if (transcript.ItemsPanelRoot is not VirtualizingStackPanel panel)
            return (null, 0);
        for (var index = Math.Max(0, panel.FirstRealizedIndex); index <= panel.LastRealizedIndex; index++)
        {
            if (transcript.ContainerFromIndex(index) is { } container &&
                container.TranslatePoint(default, viewer) is { } point && point.Y + container.Bounds.Height > ReadingHeaderHeight * (1 - readingProgress))
                return (transcriptRows[index].Message?.Id, point.Y);
        }
        return (null, 0);
    }

    private double UserMessageWidth
    {
        get
        {
            var width = transcriptScroll?.Viewport.Width ?? 0;
            return width > 0 ? width * (width < 560 ? 0.88 : 0.74) : double.PositiveInfinity;
        }
    }

    private void UpdateUserMessageWidths()
    {
        var width = UserMessageWidth;
        if (Field<ItemsControl>("Transcript").ItemsPanelRoot is not VirtualizingStackPanel panel)
            return;
        foreach (var bubble in panel.GetVisualDescendants().OfType<Controls.CutCornerBorder>())
            if (bubble.Classes.Contains("user"))
                bubble.MaxWidth = width;
    }

    private sealed record LivePreview(Action<string> Append, Action MarkStopped, StackPanel Panel);

    private LivePreview StartLivePreview()
    {
        var preview = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 24 };
        var title = new TextBlock { Text = "正在生成正文", Classes = { "fieldLabel" } };
        var panel = new StackPanel { Spacing = 6, Children = { title, preview } };
        previewEntry = new Border { Classes = { "message", "assistant" }, Child = panel, Margin = new Thickness(0, 0, 0, 10) };
        followPreview = transcriptScroll is null || NearBottom(transcriptScroll);
        Field<TextBlock>("EmptyChat").IsVisible = false;
        transcriptRows.Add(new MessageRow(default, null, false, previewEntry, First: transcriptRows.Count == 0));
        if (followPreview)
            Dispatcher.UIThread.Post(ScrollToLatest, DispatcherPriority.Loaded);
        var activePreview = previewEntry;
        var lastPaint = 0L;
        var text = new System.Text.StringBuilder();
        var progressScheduled = 0;
        void UpdatePreview(string part)
        {
            lock (text)
            {
                text.Append(part);
                if (progressScheduled != 0)
                    return;
                progressScheduled = 1;
            }
            Dispatcher.UIThread.Post(() =>
            {
                void Paint()
                {
                    if (previewEntry != activePreview || lifetime.IsCancellationRequested)
                        return;
                    lock (text)
                    {
                        preview.Text = text.ToString();
                        progressScheduled = 0;
                    }
                    if (lastPaint == 0 && title.Text != "未完成 · 预览")
                        Status(null);
                    lastPaint = Environment.TickCount64;
                }

                var remaining = 16 - (Environment.TickCount64 - lastPaint);
                if (lastPaint != 0 && remaining > 0)
                    DispatcherTimer.RunOnce(Paint, TimeSpan.FromMilliseconds(remaining));
                else
                    Paint();
            });
        }

        void MarkStopped()
        {
            title.Text = "未完成 · 预览";
            lock (text)
                preview.Text = text.ToString();
        }

        return new(UpdatePreview, MarkStopped, panel);
    }

    private Border CreateMessage(int id, MessageRow state)
    {
        var item = state.Message!;
        var message = new StackPanel { Spacing = 5 };
        TextBlock? speaker = null;
        if (item.Archived || !item.IsAssistant)
        {
            var label = item.Archived ? (item.IsAssistant ? "旧回复 · 仅供查看" : "旧消息 · 仅供查看")
                : item.Director ? "幕后指令" : "你";
            speaker = new TextBlock { Text = label, Classes = { "fieldLabel", "speaker" } };
        }
        var content = new SelectableTextBlock
        {
            Text = item.Content,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 15,
            LineHeight = 24
        };
        if (!item.IsAssistant && item.Content.Length <= 22 &&
            !item.Content.Contains('\n') && !item.Content.Contains('\r'))
        {
            var line = new WrapPanel { ItemSpacing = 10, LineSpacing = 4 };
            if (speaker != null)
            {
                speaker.Margin = new Thickness(0, 5, 0, 0);
                line.Children.Add(speaker);
            }
            content.Margin = new Thickness(0, 2, 0, 0);
            line.Children.Add(content);
            if (state.EditReply is int inlineReply)
                line.Children.Add(EditActions(id, item, inlineReply));
            message.Children.Add(line);
        }
        else
        {
            if (speaker != null)
                message.Children.Add(speaker);
            message.Children.Add(content);
            if (state.EditReply is int replyId)
                message.Children.Add(EditActions(id, item, replyId));
        }
        AddMessageSources(message, item);
        if (state.ReplyActions)
            message.Children.Add(ReplyActions(id, item));
        Border entry = item.IsAssistant ? new Border() : new Controls.CutCornerBorder();
        entry.Classes.Add("message");
        entry.Classes.Add(item.IsAssistant ? "assistant" : "user");
        entry.Child = message;
        entry.Margin = new Thickness(0, 0, 0, 10);
        if (!item.IsAssistant)
        {
            entry.HorizontalAlignment = HorizontalAlignment.Right;
            entry.MaxWidth = UserMessageWidth;
        }
        return entry;
    }
}
