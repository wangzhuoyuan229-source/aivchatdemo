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
    private bool archiveList;
    private readonly Notice statusNotice;
    private int? renaming;
    private bool updatingSettings;
    private bool manualProfile;
    private ChatConnection? savedConnection;

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        AddPressFeedback(this);
        statusNotice = new Notice(Field<Border>("StatusBar"), Field<TextBlock>("StatusText"));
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
            Field<TextBox>("Endpoint").PropertyChanged += (_, change) =>
            {
                if (change.Property == TextBox.TextProperty)
                    UpdateKeyState();
            };
            Field<TextBox>("ApiKey").PropertyChanged += (_, change) =>
            {
                if (change.Property == TextBox.TextProperty && !updatingSettings)
                {
                    Perform(FillFromKey);
                    UpdateKeyState();
                }
            };
        }
        catch
        {
            Field<Button>("ArchiveButton").IsEnabled = false;
            Field<Button>("NewButton").IsEnabled = false;
            Field<Button>("SettingsButton").IsEnabled = false;
            Field<Button>("ListButton").IsEnabled = false;
            Status("无法初始化本机轻量数据库。请检查数据目录的写入权限后重启。", persistent: true);
        }
        InitializeTranscript();
        Opened += (_, _) =>
        {
            if (currentPage == "ConversationListPage")
                PlayStartupMotion();
            ResumeTitles();
        };
        SizeChanged += (_, _) =>
        {
            StopNavigationMotion();
            StopReadingMotion();
            QueueReadingHeaderUpdate();
        };
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            StopReadingMotion();
            StopNavigationMotion();
        };
    }

    private T Field<T>(string name) where T : Control => this.FindControl<T>(name)!;

    private void Status(string? text, bool persistent = false) => statusNotice.Show(text, persistent);

    private void Show(string page)
    {
        var previous = currentPage;
        var oldTitle = previous == "ChatPage" ? CaptureTitle(ReadingTitleForReturn()) : null;
        var flyingTitle = createdFrom is null && transitionConversation == displayedConversation
            ? CaptureTitle(transitionTitle)
            : null;
        if (previous == "ConversationListPage" && page == "ChatPage" && displayedConversation is int id &&
            titleRows.TryGetValue(id, out var row))
            oldTitle = createdFrom ?? CaptureTitle(row.Title);
        if (previous == "ConversationListPage" && page == "ChatPage")
            listOffset = Field<ScrollViewer>("ConversationListScroll").Offset;
        StopNavigationMotion();
        StopReadingMotion();
        currentPage = page;
        foreach (var name in new[] { "ConversationListPage", "ChatPage", "SettingsPage", "MemoryPage", "RenamePage" })
            Field<Control>(name).IsVisible = name == page;
        var home = page == "ConversationListPage" && !archiveList;
        Field<Button>("ListButton").IsVisible = !home;
        Field<Button>("ListButton").Content = archiveList && page == "ChatPage" ? "返回归档" : "返回会话列表";
        Field<Button>("SettingsButton").IsVisible = home;
        Field<Button>("ArchiveButton").IsVisible = home;
        Status(null);
        if (page != "ChatPage")
            PaintReadingHeader(0);
        else if (previous == "ConversationListPage")
        {
            PaintReadingHeader(0);
            BeginReadingEntrance();
        }
        else
            QueueReadingHeaderUpdate();
        AnimateNavigation(previous, page, flyingTitle ?? oldTitle);
    }

    private void RefreshList(bool archived = false)
    {
        var stack = Field<StackPanel>("ConversationItems");
        var items = store!.ListConversations(archived);
        if (listIds.SequenceEqual(items.Select(item => item.Id)) && listArchive == archived)
        {
            foreach (var item in items)
                UpdateListTitle(item);
            return;
        }
        listIds = items.Select(item => item.Id).ToArray();
        listArchive = archived;
        titleRows.Clear();
        stack.Children.Clear();
        archiveList = archived;
        Field<Button>("NewButton").IsVisible = !archived;
        Field<TextBlock>("ListLabel").Text = archived ? "// ARCHIVE" : "// CONVERSATIONS";
        Field<TextBlock>("ListHeading").Text = archived ? "已归档会话" : "会话列表";
        Field<TextBlock>("EmptyListText").Text = archived ? "暂无归档会话。" : "还没有会话。选择「新建」开始聊天。";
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
            var title = new TextBlock { MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis };
            var time = new TextBlock { Classes = { "muted" }, FontSize = 12, MinHeight = 16 };
            var heading = new StackPanel { Children = { title, time }, VerticalAlignment = VerticalAlignment.Center, MinHeight = 36 };
            Grid.SetColumn(heading, 1);
            label.Children.Add(heading);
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
            titleRows[item.Id] = (title, time, button);
            UpdateListTitle(item);
            if (archived)
            {
                button.Click += (_, _) => Perform(() => ShowTranscript(item, readOnly: true));
                stack.Children.Add(button);
                stack.Children.Add(new Border { Classes = { "rule" } });
                continue;
            }
            button.Click += (_, _) => Perform(() => OpenChat(item.Id));
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                ColumnSpacing = 6,
                Margin = new Thickness(0, 7)
            };
            row.Children.Add(button);
            var rename = new Button { Classes = { "rowAction" }, Content = "重命名", VerticalAlignment = VerticalAlignment.Center };
            rename.Click += (_, _) => Perform(() =>
            {
                if (store!.GetConversation(item.Id) is { } latest)
                    OpenRename(latest);
            });
            Grid.SetColumn(rename, 1);
            row.Children.Add(rename);
            var hide = new Button { Classes = { "rowAction" }, Content = "归档", VerticalAlignment = VerticalAlignment.Center };
            hide.Click += (_, _) => Perform(() => HideConversation(item.Id));
            Grid.SetColumn(hide, 2);
            row.Children.Add(hide);
            stack.Children.Add(row);
            stack.Children.Add(new Border { Classes = { "rule" } });
        }
    }

    private void OpenArchive(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        listOffset = default;
        RefreshList(archived: true);
        Show("ConversationListPage");
        Field<ScrollViewer>("ConversationListScroll").Offset = default;
        FadeSlide(Field<Grid>("ConversationListPage"), 120, 0);
    });

    private void OpenConversations(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        var leavingArchive = archiveList && currentPage == "ConversationListPage";
        RefreshList(archived: archiveList && currentPage == "ChatPage");
        Show("ConversationListPage");
        if (leavingArchive)
        {
            Field<ScrollViewer>("ConversationListScroll").Offset = default;
            FadeSlide(Field<Grid>("ConversationListPage"), 120, 0);
        }
    });

    private void CreateConversation(object? sender, RoutedEventArgs e) => Perform(() =>
    {
        if (currentPage != "ConversationListPage" || archiveList)
            return;
        createdFrom = CaptureTitle(Field<Button>("NewButton"), "新建");
        var conversation = store!.CreateConversation();
        RefreshList();
        OpenChat(conversation.Id);
        Field<TextBox>("Composer").Focus();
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
        ShowTranscript(item, readOnly: false);
        ScheduleOrganizing(id);
    }

    private void ShowTranscript(Conversation item, bool readOnly)
    {
        Field<Border>("ComposerPanel").IsVisible = !readOnly;
        Field<WrapPanel>("ChatActions").IsVisible = !readOnly;
        Field<WrapPanel>("AuthorOptions").IsVisible = !readOnly;
        Field<Button>("StoryButton").IsVisible = !readOnly;
        Field<TextBlock>("ChatLabel").Text = readOnly ? "// ARCHIVE  ·  仅供查看" : "// CONVERSATION";
        displayedConversation = item.Id;
        UpdateChatTitle(item);
        Field<TextBlock>("EmptyChat").Text = readOnly ? "该会话没有消息。" : "输入消息，开始对话。";
        RenderTranscript(item.Id, readOnly, keepPreview: true, fromList: currentPage == "ConversationListPage");
        Show("ChatPage");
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
        deferredTitles.Remove(id);
        RefreshList();
        Show("ConversationListPage");
    });

    private void HideConversation(int id)
    {
        store!.Hide(id);
        deferredTitles.Remove(id);
        if (selected == id)
        {
            selected = null;
            Field<TextBox>("Composer").Text = string.Empty;
        }
        RefreshList();
        Status("会话已归档，可在「归档」中查看。");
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
        FillFromKey();
        UpdateKeyState();
        Show("SettingsPage");
    }

    private void UpdateKeyState()
    {
        var key = Field<TextBox>("ApiKey");
        var reusable = !string.IsNullOrWhiteSpace(savedConnection?.ApiKey) &&
            RemoteApiEndpointPolicy.TryNormalize(Field<TextBox>("Endpoint").Text, out var endpoint, out _) &&
            endpoint.ToString().TrimEnd('/') == savedConnection.Endpoint;
        key.PlaceholderText = reusable ? "●●●●●●●●" : "输入 API Key";
        Field<TextBlock>("KeyState").Text = !string.IsNullOrWhiteSpace(key.Text) ? "已输入新密钥，尚未保存"
            : reusable ? "已保存到本机 · 留空沿用，输入新密钥可替换"
            : savedConnection is null ? "尚未保存 API Key" : "端点已变更，请为新端点输入密钥";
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
        ResumeTitles();
    });

    private async void ProbeConnection(object? sender, RoutedEventArgs e) => await RunAsync(async ct =>
    {
        using var transport = new RemoteChatModel(EditedConnection(), probe: true);
        Status("正在测试连接…", persistent: true);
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
        var originalRevision = store.GetConversation(id)?.Revision;
        var options = newMessage ? retryOptions ?? ReadTurnOptions() : new TurnOptions();
        var edit = newMessage ? editingReply : null;
        if (newMessage)
            ResetLoreOption();
        Status("正在等待模型回复…", persistent: true);
        using var transport = new RemoteChatModel(settings);
        using var wiki = new LoreSearchService();
        var lookup = new InteractiveLoreSearch(this, wiki);
        var chat = new ChatOrchestrator(store, transport, lookup, interactive: true);
        RefreshTranscript(id);
        var preview = StartLivePreview();
        try
        {
            if (rewrite is int version)
                await chat.RewriteAsync(id, version, direction ?? "", preview.Append, ct);
            else if (direction is not null)
                await chat.ContinueAsync(id, direction, preview.Append, ct);
            else
                await chat.StreamAsync(id, input, options, edit, preview.Append, ct,
                    correcting: () => Status("正在修正剧情冲突…", persistent: true));
        }
        catch
        {
            preview.MarkStopped();
            var retry = new Button { Content = "重新生成", Classes = { "rowAction" } };
            retry.Click += async (_, _) =>
            {
                if (busy || selected != id || store.GetConversation(id)?.Revision != originalRevision
                    || newMessage && (composer.Text != input || editingReply != edit))
                {
                    Status("草稿或会话已变化，请从当前消息重新发送。");
                    return;
                }
                await GenerateAsync(direction, rewrite, options with { Lore = null });
            };
            preview.Panel.Children.Add(retry);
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
        ScheduleTitle(id);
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
        if (selected is { } id)
            ShowMemoryChoices(id);
    });

    private void ShowMemoryChoices(int id)
    {
        var stack = Field<StackPanel>("MemoryItems");
        stack.Children.Clear();
        var choices = store!.ListMemoryChoices(id);
        var inheritance = store.ListInheritanceSources(id);
        stack.Children.Add(new TextBlock { Text = "本会话记忆", Classes = { "fieldLabel" } });
        var own = store.ListLocalMemoryHistory(id);
        if (own.Count == 0)
            stack.Children.Add(new TextBlock { Text = "还没有整理出的记忆。", Classes = { "muted" } });
        foreach (var item in own)
        {
            var fact = item.Fact;
            var label = item.Current ? "当前" : "历史";
            if (item.Manual)
                label += " · 人工纠正";
            if (item.Locked)
                label += " · 已锁定";
            stack.Children.Add(new TextBlock { Text = label, Classes = { "muted" } });
            stack.Children.Add(new SelectableTextBlock { Text = fact.Text, TextWrapping = TextWrapping.Wrap });

            var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
            if (fact.Evidence > 0 && fact.EvidenceVersion is not null)
            {
                var sourceButton = new Button { Content = "查看原文", Classes = { "rowAction" } };
                sourceButton.Click += async (_, _) => await ShowMemoryEvidenceAsync(id, fact);
                actions.Children.Add(sourceButton);
            }
            else
                actions.Children.Add(new TextBlock { Text = "原文不可定位", Classes = { "muted" } });

            if (item.Current)
            {
                var edit = new Button { Content = "纠正", Classes = { "rowAction" } };
                edit.Click += async (_, _) => await EditMemoryAsync(id, item);
                actions.Children.Add(edit);
            }
            var pin = new Button { Content = item.Locked ? "解锁" : "锁定", Classes = { "rowAction" } };
            pin.Click += (_, _) => Perform(() =>
            {
                store.SetLocalMemoryLock(id, item.Id, !item.Locked);
                ShowMemoryChoices(id);
            });
            actions.Children.Add(pin);
            var forget = new Button { Content = "删除记忆", Classes = { "rowAction" } };
            forget.Click += async (_, _) => await ForgetMemoryAsync(id, item);
            actions.Children.Add(forget);
            stack.Children.Add(actions);
        }
        if (inheritance.Count != 0)
        {
            stack.Children.Add(new TextBlock { Text = "只读继承会话", Classes = { "fieldLabel" } });
            foreach (var source in inheritance)
            {
                var toggle = new CheckBox { Content = source.Title, IsChecked = source.Selected };
                toggle.IsCheckedChanged += (_, _) =>
                {
                    Perform(() => store.SetInheritance(id, source.Id, toggle.IsChecked == true));
                    Perform(() => ShowMemoryChoices(id));
                };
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
    }

    private async Task ForgetMemoryAsync(int id, LocalMemory item)
    {
        if (busy)
            return;
        var dialog = CreateDialog("删除记忆", out var content);
        content.Children.Add(new SelectableTextBlock { Text = item.Fact.Text, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = "历史对话仍可查看。应用会清除摘要，并停止把旧对话和无法追溯的相关记忆发给模型。",
            TextWrapping = TextWrapping.Wrap
        });
        var forget = new Button { Content = "删除记忆", Classes = { "primary" } };
        forget.Click += (_, _) => Perform(() =>
        {
            store!.ForgetLocalMemory(id, item.Id);
            dialog.CloseWithMotion(true);
            ShowMemoryChoices(id);
        });
        content.Children.Add(forget);
        var cancel = new Button { Content = "取消", Classes = { "rowAction" } };
        cancel.Click += (_, _) => dialog.CloseWithMotion();
        content.Children.Add(cancel);
        await dialog.ShowDialog(this);
    }

    private async Task EditMemoryAsync(int id, LocalMemory item)
    {
        if (busy)
            return;
        var dialog = CreateDialog("纠正记忆", out var content);
        var editor = new TextBox { Text = item.Fact.Text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxLength = 180 };
        content.Children.Add(editor);
        var apply = new Button { Content = "保存纠正", Classes = { "primary" } };
        apply.Click += (_, _) => Perform(() =>
        {
            store!.CorrectLocalMemory(id, item.Id, editor.Text ?? "");
            dialog.CloseWithMotion(true);
            ShowMemoryChoices(id);
        });
        content.Children.Add(apply);
        var cancel = new Button { Content = "取消", Classes = { "rowAction" } };
        cancel.Click += (_, _) => dialog.CloseWithMotion();
        content.Children.Add(cancel);
        await dialog.ShowDialog(this);
    }

    private async Task ShowMemoryEvidenceAsync(int id, MemoryFact fact)
    {
        try
        {
            var message = store!.ReadMessages(id, fact.Evidence - 1, fact.Evidence).SingleOrDefault();
            var text = message is null ? null : message.SelectedVersion == fact.EvidenceVersion
                ? message.Content
                : store.ReadReplyVersions(message.Id).FirstOrDefault(version => version.Number == fact.EvidenceVersion)?.Content;
            if (text is null)
            {
                Status("原文不可定位。");
                return;
            }
            var dialog = CreateDialog("记忆原文", out var content);
            content.Children.Add(new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            var close = new Button { Content = "返回记忆", Classes = { "rowAction" } };
            close.Click += (_, _) => dialog.CloseWithMotion();
            content.Children.Add(close);
            await dialog.ShowDialog(this);
        }
        catch (Exception error)
        {
            ShowError(error);
        }
    }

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
        foreach (var name in new[] { "NewButton", "ArchiveButton", "ListButton", "SettingsButton", "SendButton", "SaveSettingsButton", "ProbeButton" })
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
