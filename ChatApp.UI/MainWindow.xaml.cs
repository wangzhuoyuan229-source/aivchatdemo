using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;
using ChatApp.Core.Security;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Lightweight;

namespace ChatApp.UI;

public partial class MainWindow : Window
{
    private readonly ConversationStore? store;
    private readonly CancellationTokenSource lifetime = new();
    private int? selected;
    private bool busy;
    private int? renaming;
    private bool updatingSettings;
    private bool manualProfile;
    private ChatConnection? savedConnection;

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        try
        {
            store = new ConversationStore(ConversationStore.DefaultPath);
            RefreshList();
            var provider = Field<ComboBox>("Provider");
            provider.ItemsSource = ChatProvider.Presets;
            provider.SelectionChanged += (_, _) =>
            {
                if (updatingSettings || provider.SelectedItem is not ChatProvider preset)
                    return;
                manualProfile = true;
                SetProfile(preset.Endpoint, preset.Model, "已填入服务商预设，可修改端点和模型。");
            };
            Field<TextBox>("ApiKey").PropertyChanged += (_, change) =>
            {
                if (change.Property == TextBox.TextProperty && !updatingSettings)
                    Perform(FillFromKey);
            };
        }
        catch
        {
            Field<Button>("NewButton").IsEnabled = false;
            Field<Button>("SettingsButton").IsEnabled = false;
            Field<Button>("ListButton").IsEnabled = false;
            Status("无法初始化本机轻量数据库。请检查数据目录的写入权限后重启。");
        }
        Closed += (_, _) => lifetime.Cancel();
    }

    private T Field<T>(string name) where T : Control => this.FindControl<T>(name)!;

    private void Status(string? text)
    {
        Field<TextBlock>("StatusText").Text = text;
        Field<Border>("StatusBar").IsVisible = !string.IsNullOrEmpty(text);
    }

    private void Show(string page)
    {
        foreach (var name in new[] { "ConversationListPage", "ChatPage", "SettingsPage", "MemoryPage", "RenamePage" })
            Field<Control>(name).IsVisible = name == page;
        Field<Button>("ListButton").IsVisible = page != "ConversationListPage";
        Field<Button>("SettingsButton").IsVisible = page == "ConversationListPage";
        Status(null);
    }

    private void RefreshList()
    {
        var stack = Field<StackPanel>("ConversationItems");
        stack.Children.Clear();
        var items = store!.ListConversations();
        Field<Border>("EmptyConversations").IsVisible = items.Count == 0;
        Field<TextBlock>("ConversationCount").Text = $"共 {items.Count} 个会话";
        foreach (var item in items)
        {
            var label = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
            label.Children.Add(new TextBlock
            {
                Text = $"#{item.Id:D3}",
                Classes = { "eyebrow" },
                VerticalAlignment = VerticalAlignment.Center
            });
            var title = new TextBlock
            {
                Text = item.Title,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(title, 1);
            label.Children.Add(title);
            var arrow = new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(arrow, 2);
            label.Children.Add(arrow);
            var button = new Button
            {
                Classes = { "open" },
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinHeight = 50
            };
            AutomationProperties.SetName(button, item.Title);
            button.Click += (_, _) => Perform(() => OpenChat(item.Id));
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                ColumnSpacing = 6,
                Margin = new Thickness(0, 7)
            };
            row.Children.Add(button);
            var rename = new Button { Classes = { "rowAction" }, Content = "重命名", VerticalAlignment = VerticalAlignment.Center };
            rename.Click += (_, _) => Perform(() => OpenRename(item));
            Grid.SetColumn(rename, 1);
            row.Children.Add(rename);
            var hide = new Button { Classes = { "rowAction" }, Content = "从列表隐藏", VerticalAlignment = VerticalAlignment.Center };
            hide.Click += (_, _) => Perform(() => HideConversation(item.Id));
            Grid.SetColumn(hide, 2);
            row.Children.Add(hide);
            stack.Children.Add(row);
            stack.Children.Add(new Border { Classes = { "rule" } });
        }
    }

    private void OpenConversations(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        RefreshList();
        Show("ConversationListPage");
    });

    private void CreateConversation(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        var conversation = store!.CreateConversation();
        RefreshList();
        OpenChat(conversation.Id);
    });

    private void OpenChat(int id)
    {
        var item = store!.GetConversation(id);
        if (item is null)
        {
            selected = null;
            RefreshList();
            Show("ConversationListPage");
            return;
        }
        if (selected != id)
        {
            EndEditing();
            Field<TextBox>("Composer").Text = string.Empty;
            ResetLoreOption();
            Field<CheckBox>("DirectorOption").IsChecked = false;
        }
        selected = id;
        Field<WrapPanel>("AuthorOptions").IsVisible = true;
        Field<Button>("StoryButton").IsVisible = true;
        Field<TextBlock>("ConversationTitle").Text = item.Title;
        RefreshTranscript(id);
        Show("ChatPage");
        ScheduleOrganizing(id);
    }

    private void RefreshTranscript(int id)
    {
        var transcript = Field<StackPanel>("Transcript");
        transcript.Children.Clear();
        var messages = store!.ReadMessages(id, includeArchive: true);
        Field<TextBlock>("EmptyChat").IsVisible = messages.Count == 0;
        var lastPair = messages.Count >= 2 && messages[^1].IsAssistant && !messages[^2].IsAssistant && !messages[^2].Archived;
        foreach (var item in messages)
        {
            var label = new TextBlock { Text = item.Archived ? (item.IsAssistant ? "旧回复 · 仅供查看" : "旧消息 · 仅供查看") : item.IsAssistant ? "小说正文" : item.Director ? "幕后指令" : "你", Classes = { "fieldLabel" } };
            var message = new StackPanel { Spacing = 7 };
            message.Children.Add(label);
            message.Children.Add(new SelectableTextBlock
            {
                Text = item.Content,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 15,
                LineHeight = 24
            });
            AddMessageSources(message, item);
            if (lastPair && item.Id == messages[^2].Id)
                message.Children.Add(EditActions(id, item, messages[^1].Id));
            if (item.Id == messages[^1].Id && item.IsAssistant && !item.Archived)
                message.Children.Add(ReplyActions(id, item));
            var entry = new Border { Classes = { "message" }, Child = message };
            if (!item.IsAssistant)
                entry.Classes.Add("user");
            transcript.Children.Add(entry);
        }
        Dispatcher.UIThread.Post(Field<ScrollViewer>("TranscriptScroll").ScrollToEnd, DispatcherPriority.Loaded);
    }

    private void OpenRename(Conversation item)
    {
        renaming = item.Id;
        var title = Field<TextBox>("NewTitle");
        title.Text = item.Title;
        Show("RenamePage");
        title.Focus();
        title.SelectAll();
    }

    private void SaveRename(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        if (renaming is not { } id)
            return;
        store!.Rename(id, Field<TextBox>("NewTitle").Text ?? string.Empty);
        renaming = null;
        RefreshList();
        Show("ConversationListPage");
    });

    private void HideConversation(int id)
    {
        store!.Hide(id);
        if (selected == id)
        {
            selected = null;
            Field<TextBox>("Composer").Text = string.Empty;
        }
        RefreshList();
        Status("会话已隐藏，数据保存在本机。");
    }

    private void SetProfile(string? endpoint, string? model, string hint)
    {
        updatingSettings = true;
        try
        {
            Field<ComboBox>("Provider").SelectedItem = ChatProvider.Presets.FirstOrDefault(p => p.Endpoint == endpoint);
            Field<TextBox>("Endpoint").Text = endpoint;
            Field<TextBox>("Model").Text = model;
            Field<TextBlock>("ProfileHint").Text = hint;
        }
        finally { updatingSettings = false; }
    }

    private void FillFromKey()
    {
        var key = Field<TextBox>("ApiKey").Text?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            manualProfile = false;
            SetProfile(savedConnection?.Endpoint, savedConnection?.Model,
                savedConnection is null ? "粘贴 Key，或选择服务商填写端点和模型。" : "当前使用本机保存的配置。");
            return;
        }
        if (store!.FindKeyProfile(key) is { } known)
        {
            manualProfile = false;
            SetProfile(known.Endpoint, known.Model, "已按此 Key 回填上次保存的配置。");
        }
        else if (ChatProvider.Suggest(key) is { } preset)
        {
            manualProfile = false;
            SetProfile(preset.Endpoint, preset.Model, "已根据 Key 格式推荐服务商，请核对端点和模型。");
        }
        else if (!manualProfile)
        {
            SetProfile(null, null, "此 Key 的格式无法确定服务商。选择服务商即可填入预设，也可手动填写。");
        }
    }

    private void OpenSettings(object? sender, RoutedEventArgs e) => Perform(ShowSettings);

    private void ShowSettings()
    {
        savedConnection = store!.LoadSettings();
        var key = Field<TextBox>("ApiKey");
        updatingSettings = true;
        try { key.Text = string.Empty; }
        finally { updatingSettings = false; }
        key.PlaceholderText = savedConnection is null ? "输入 API Key" : "已保存，留空可继续使用";
        FillFromKey();
        Show("SettingsPage");
    }

    private ChatConnection EditedConnection()
    {
        var endpoint = RemoteApiEndpointPolicy.NormalizeOrThrow(Field<TextBox>("Endpoint").Text).ToString().TrimEnd('/');
        var name = (Field<TextBox>("Model").Text ?? string.Empty).Trim();
        var key = (Field<TextBox>("ApiKey").Text ?? string.Empty).Trim();
        if (key.Length == 0 && store!.LoadSettings() is { } saved &&
            string.Equals(endpoint, saved.Endpoint, StringComparison.Ordinal))
            key = saved.ApiKey;
        if (name.Length == 0 || key.Length == 0)
            throw new InvalidOperationException("请填写聊天模型和该端点的 API Key。");
        return new(endpoint, name, key);
    }

    private void SaveSettings(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        store!.SaveSettings(EditedConnection());
        ShowSettings();
        Status("聊天 API 设置已保存到本机。");
    });

    private async void ProbeConnection(object? sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        using var transport = new RemoteChatModel(EditedConnection(), probe: true);
        Status("正在测试连接…");
        await transport.CompleteAsync(ChatPurpose.Probe, [new(ChatSpeaker.User, "回复 OK。")], ct);
        Status("聊天模型连接成功。");
    });

    private async void SendMessage(object? sender, RoutedEventArgs e) => await SendAsync();

    private async void ComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            e.Handled = true;
            await SendAsync();
        }
    }

    private Task SendAsync() => GenerateAsync(null, null, null);

    private Task GenerateAsync(string? direction, int? rewrite, TurnOptions? retryOptions) => RunAsync(async ct =>
    {
        if (selected is not { } id)
            return;
        var composer = Field<TextBox>("Composer");
        var input = composer.Text ?? string.Empty;
        if (direction is null && rewrite is null && string.IsNullOrWhiteSpace(input))
            return;
        var settings = store!.LoadSettings() ??
            throw new InvalidOperationException("请先在设置中填写聊天端点、模型名和 API Key。");
        var newMessage = direction is null && rewrite is null;
        var options = newMessage ? retryOptions ?? ReadTurnOptions() : new TurnOptions();
        var edit = newMessage ? editingReply : null;
        if (newMessage)
            ResetLoreOption();
        Status("正在等待模型回复…");
        using var transport = new RemoteChatModel(settings);
        using var wiki = new MoegirlSearch();
        var lookup = new InteractiveLoreSearch(this, wiki);
        var chat = new ChatOrchestrator(store, transport, lookup, interactive: true);
        RefreshTranscript(id);
        var preview = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 24 };
        var title = new TextBlock { Text = "正在生成正文", Classes = { "fieldLabel" } };
        var panel = new StackPanel { Spacing = 6, Children = { title, preview } };
        Field<StackPanel>("Transcript").Children.Add(new Border { Classes = { "message" }, Child = panel });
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
                lock (text)
                {
                    preview.Text = text.ToString();
                    progressScheduled = 0;
                    if (title.Text != "未完成 · 预览")
                        Status(null);
                }
            });
        }
        try
        {
            if (rewrite is int version)
                await chat.RewriteAsync(id, version, direction ?? "", UpdatePreview, ct);
            else if (direction is not null)
                await chat.ContinueAsync(id, direction, UpdatePreview, ct);
            else
                await chat.StreamAsync(id, input, options, edit, UpdatePreview, ct, () => Status("正在整理剧情…"));
        }
        catch
        {
            title.Text = "未完成 · 预览";
            var retry = new Button { Content = "重新生成", Classes = { "rowAction" } };
            retry.Click += async (_, _) =>
            {
                if (busy || selected != id || newMessage && (composer.Text != input || editingReply != edit))
                {
                    Status("草稿或会话已变化，请从当前消息重新发送。");
                    return;
                }
                await GenerateAsync(direction, rewrite, options with { Lore = null });
            };
            panel.Children.Add(retry);
            throw;
        }
        if (edit.HasValue)
            EndEditing();
        else if (newMessage)
        {
            composer.Text = string.Empty;
            Field<CheckBox>("DirectorOption").IsChecked = false;
        }
        RefreshTranscript(id);
        ScheduleOrganizing(id);
        Status(lookup.ResultNotice);
    });

    private readonly Dictionary<int, int> organizing = [];

    private void ScheduleOrganizing(int id)
    {
        if (store is null || store.ReadConfirmedTail(id) == 0)
            return;
        if (organizing.TryGetValue(id, out var count))
        {
            organizing[id] = count + 1;
            return;
        }
        organizing.Add(id, 0);
        _ = OrganizeConversationAsync(id);
    }

    private async Task OrganizeConversationAsync(int id)
    {
        try
        {
            int observed;
            do
            {
                observed = organizing[id];
                try
                {
                    await Task.Run(async () =>
                    {
                        if (store?.LoadSettings() is not { } settings)
                            return;
                        using var transport = new RemoteChatModel(settings);
                        await new ChatOrchestrator(store, transport, interactive: true).OrganizeAsync(id, lifetime.Token);
                    }, lifetime.Token);
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
                catch
                {
                    System.Diagnostics.Trace.TraceWarning("后台剧情整理未完成，下次打开或发送时继续。");
                }
            } while (observed != organizing[id] && !lifetime.IsCancellationRequested);
        }
        finally
        {
            organizing.Remove(id);
        }
    }

    private void OpenMemoryChoices(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        if (selected is not { } id)
            return;
        var stack = Field<StackPanel>("MemoryItems");
        stack.Children.Clear();
        var choices = store!.ListMemoryChoices(id);
        var inheritance = store.ListInheritanceSources(id);
        if (inheritance.Count != 0)
        {
            stack.Children.Add(new TextBlock { Text = "只读继承会话", Classes = { "fieldLabel" } });
            foreach (var source in inheritance)
            {
                var toggle = new CheckBox { Content = source.Title, IsChecked = source.Selected };
                toggle.IsCheckedChanged += (_, _) => Perform(() => store.SetInheritance(id, source.Id, toggle.IsChecked == true));
                stack.Children.Add(toggle);
            }
            stack.Children.Add(new TextBlock { Text = "逐条选择记忆", Classes = { "fieldLabel" } });
        }
        Field<TextBlock>("MemoryDescription").Text = choices.Count == 0
            ? "其他会话还没有可引用的记忆。"
            : "为当前会话逐条勾选。只有与本轮问题相关的条目才会进入模型请求。";
        var sources = choices.GroupBy(item => (item.SourceConversationId, item.SourceTitle)).ToArray();
        foreach (var group in sources)
        {
            var title = group.Key.SourceTitle;
            if (sources.Count(source => source.Key.SourceTitle == title) > 1)
                title = $"{title}（#{group.Key.SourceConversationId}）";
            stack.Children.Add(new Border { Classes = { "rule" }, Margin = new Thickness(0, 8, 0, 3) });
            stack.Children.Add(new TextBlock { Text = title, Classes = { "fieldLabel" }, TextWrapping = TextWrapping.Wrap });
            foreach (var memory in group)
            {
                var checkBox = new CheckBox
                {
                    Classes = { "memory" },
                    Content = new TextBlock { Text = memory.Content, TextWrapping = TextWrapping.Wrap },
                    IsChecked = memory.Selected
                };
                AutomationProperties.SetName(checkBox, memory.Content);
                checkBox.IsCheckedChanged += (_, _) =>
                {
                    try
                    {
                        store.SetMemoryReference(id, memory.Id, checkBox.IsChecked == true);
                    }
                    catch
                    {
                        Status("无法保存记忆选择。请重新打开此页后重试。");
                        checkBox.IsEnabled = false;
                    }
                };
                stack.Children.Add(checkBox);
            }
        }
        Show("MemoryPage");
    });

    private void ReturnToChat(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        if (selected is { } id)
            OpenChat(id);
    });

    private void Perform(Action action)
    {
        if (busy || store is null)
            return;
        try
        {
            action();
        }
        catch (Exception error)
        {
            ShowError(error);
        }
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (busy || store is null)
            return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        currentOperation = cancellation;
        SetBusy(true);
        try
        {
            await operation(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!lifetime.IsCancellationRequested)
                Status("操作已停止，草稿已保留。");
        }
        catch (Exception error)
        {
            ShowError(error);
        }
        finally
        {
            currentOperation = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        foreach (var name in new[] { "NewButton", "ListButton", "SettingsButton", "SendButton", "SaveSettingsButton", "ProbeButton" })
            Field<Button>(name).IsEnabled = !value;
        Field<TextBox>("Composer").IsReadOnly = value;
        Field<WrapPanel>("AuthorOptions").IsEnabled = !value;
        Field<StackPanel>("LoreTerms").IsEnabled = !value;
        Field<Button>("CancelOperation").IsVisible = value && Field<Grid>("ChatPage").IsVisible;
        Field<Button>("CancelEditButton").IsEnabled = !value;
    }

    private void ShowError(Exception error) =>
        Status(error is InvalidOperationException
            ? SecretRedaction.Redact(error.Message)
            : "操作未完成。请检查本机数据目录，或在设置中测试聊天连接后重试。");
}
