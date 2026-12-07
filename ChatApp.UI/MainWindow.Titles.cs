using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;

namespace ChatApp.UI;

public partial class MainWindow
{
    private readonly Dictionary<int, (TextBlock Title, TextBlock Time, Button Button)> titleRows = [];
    private int[] listIds = [];
    private bool? listArchive;
    private ConversationTitleService? titleService;

    private static string? DisplayTime(Conversation conversation) =>
        conversation.TitleState is ConversationTitleState.Automatic or ConversationTitleState.Manual
            ? conversation.CreatedAt?.ToLocalTime().ToString("yyyy.MM.dd  HH:mm", CultureInfo.InvariantCulture)
            : null;

    private void UpdateListTitle(Conversation item, bool animate = false)
    {
        if (!titleRows.TryGetValue(item.Id, out var row))
            return;
        UpdateTitle(row.Title, row.Time, item, animate);
        AutomationProperties.SetName(row.Button, item.Title);
    }

    private void UpdateChatTitle(Conversation item, bool animate = false)
    {
        var compact = Field<TextBlock>("CompactTitle");
        compact.Text = item.Title;
        ToolTip.SetTip(compact, item.Title);
        UpdateTitle(Field<TextBlock>("ConversationTitle"), Field<TextBlock>("ConversationTime"), item,
            animate && readingProgress == 0, reserveTime: true);
        QueueReadingHeaderUpdate();
    }

    private static void UpdateTitle(TextBlock title, TextBlock time, Conversation item, bool animate, bool reserveTime = false)
    {
        var changed = title.Text != item.Title;
        title.Text = item.Title;
        ToolTip.SetTip(title, item.Title);
        time.Text = DisplayTime(item);
        time.IsVisible = reserveTime || time.Text is not null;
        if (changed && animate && title.IsEffectivelyVisible)
        {
            FadeSlide(title, 180, 0);
            if (time.Text is not null)
                FadeSlide(time, 180, -8);
        }
    }

    private void ApplyVisibleTitle(Conversation item)
    {
        UpdateListTitle(item, animate: !archiveList);
        if (displayedConversation == item.Id && !transcriptReadOnly)
            UpdateChatTitle(item, animate: true);
    }

    private void ResumeTitles()
    {
        if (store is not null)
            _ = ResumeTitlesAsync();
    }

    private async Task ResumeTitlesAsync()
    {
        try
        {
            var ids = await Task.Run(() => store!.ListPendingTitles(), lifetime.Token);
            foreach (var id in ids)
                ScheduleTitle(id);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch
        {
            System.Diagnostics.Trace.TraceWarning("无法恢复待拟题的会话。");
        }
    }

    private void ScheduleTitle(int id)
    {
        if (store is null || lifetime.IsCancellationRequested)
            return;
        titleService ??= new(store);
        _ = RefreshTitleAsync(id, titleService);
    }

    private async Task RefreshTitleAsync(int id, ConversationTitleService service)
    {
        try
        {
            var updated = await Task.Run(async () =>
            {
                if (store!.ReadTitleDraft(id) is null || store.LoadSettings() is not { } connection)
                    return null;
                using var model = new RemoteChatModel(connection, title: true);
                var saved = await service.GenerateAsync(id, model, lifetime.Token);
                return saved ? store.GetConversation(id) : null;
            }, lifetime.Token);
            if (updated == null || lifetime.IsCancellationRequested)
                return;
            // A rename can land after the background read and before this UI callback.
            var latest = store!.GetConversation(id);
            if (latest == null || latest.TitleState != ConversationTitleState.Automatic)
                return;
            if (navigating)
                deferredTitles[id] = latest;
            else
                ApplyVisibleTitle(latest);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch
        {
            System.Diagnostics.Trace.TraceWarning("会话自动拟题未完成。");
        }
    }
}
