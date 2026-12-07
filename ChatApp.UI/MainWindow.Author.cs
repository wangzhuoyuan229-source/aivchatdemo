using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;

namespace ChatApp.UI;

public partial class MainWindow
{
    private int? editingReply;
    private string? draftBeforeEditing;
    private bool directorBeforeEditing;
    private CancellationTokenSource? currentOperation;

    private Control ReplyActions(int id, StoredMessage reply)
    {
        var actions = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        void Add(string caption, Func<Task> action)
        {
            var button = new Button { Content = caption, Classes = { "rowAction" } };
            button.Click += async (_, _) =>
            {
                if (busy || selected != id || editingReply.HasValue)
                    return;
                try { await action(); }
                catch (Exception error) { ShowError(error); }
            };
            actions.Children.Add(button);
        }

        Add("继续说", () => GenerateAsync("", null, null));
        Add("幕后控制", async () =>
        {
            if (await ReadDirectionAsync("幕后控制") is { } direction)
                await GenerateAsync(direction, null, null);
        });
        if (reply.Pending)
        {
            Add("换一版", () => GenerateAsync("", reply.Id, null));
            Add("定向改写", async () =>
            {
                if (await ReadDirectionAsync("定向改写") is { } direction)
                    await GenerateAsync(direction, reply.Id, null);
            });
            var versions = store!.ReadReplyVersions(reply.Id);
            if (versions.Count > 1)
            {
                var index = Array.FindIndex(versions.ToArray(), version => version.Selected);
                Task SelectVersion(int offset)
                {
                    store.SelectReplyVersion(id, reply.Id, versions[index + offset].Number);
                    RefreshTranscript(id);
                    ScheduleTitle(id);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        var transcript = Field<ItemsControl>("Transcript");
                        if (transcriptId == id && currentPage == "ChatPage" &&
                            transcript.ContainerFromIndex(transcriptRows.Count - 1) is Avalonia.Controls.Presenters.ContentPresenter { Child: Control entry })
                            FadeSlide(entry, 120, 0, offset * 6);
                    }, Avalonia.Threading.DispatcherPriority.Loaded);
                    return Task.CompletedTask;
                }
                if (index > 0)
                    Add("‹ 上一版", () => SelectVersion(-1));
                actions.Children.Add(new TextBlock { Text = $"{index + 1} / {versions.Count}", VerticalAlignment = VerticalAlignment.Center });
                if (index + 1 < versions.Count)
                    Add("下一版 ›", () => SelectVersion(1));
            }
        }
        if (reply.Continuation)
            Add("撤回续写", () =>
            {
                store!.WithdrawTurn(id, reply.Id);
                RefreshTranscript(id);
                ScheduleTitle(id);
                return Task.CompletedTask;
            });
        return actions;
    }

    private async Task<string?> ReadDirectionAsync(string title)
    {
        var dialog = CreateDialog(title, out var content);
        var request = new TextBox { PlaceholderText = "输入本次要求", TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxLength = 2000 };
        var confirm = new Button { Content = "生成", Classes = { "primary" }, IsDefault = true };
        confirm.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(request.Text))
                dialog.CloseWithMotion(request.Text.Trim());
        };
        content.Children.Add(request);
        content.Children.Add(confirm);
        return await dialog.ShowDialog<string?>(this);
    }

    private void LoreOptionChanged(object? sender, RoutedEventArgs e)
    {
        if (this.FindControl<StackPanel>("LoreTerms") is not { } terms)
            return;
        var visible = Field<CheckBox>("LoreOption").IsChecked == true;
        if (terms.IsVisible == visible && visible)
        {
            ResetSlide(terms);
            terms.IsHitTestVisible = true;
            terms.IsEnabled = true;
            return;
        }
        if (visible)
        {
            terms.IsVisible = true;
            FadeSlide(terms, 150, -4);
        }
        else if (terms.IsVisible)
        {
            terms.IsHitTestVisible = false;
            terms.IsEnabled = false;
            FadeSlide(terms, 120, 0, startOpacity: terms.Opacity, completed: () =>
            {
                terms.IsVisible = Field<CheckBox>("LoreOption").IsChecked == true;
                terms.IsHitTestVisible = true;
                terms.IsEnabled = true;
            }, endOpacity: 0);
        }
    }

    private void ResetLoreOption()
    {
        Field<CheckBox>("LoreOption").IsChecked = false;
        Field<TextBox>("LoreRole").Text = "";
        Field<TextBox>("LoreWork").Text = "";
    }

    private TurnOptions ReadTurnOptions()
    {
        LoreQuery? query = null;
        if (Field<CheckBox>("LoreOption").IsChecked == true)
        {
            var role = Field<TextBox>("LoreRole").Text?.Trim();
            if (string.IsNullOrEmpty(role))
                throw new InvalidOperationException("本轮联网需要填写公开角色名。");
            query = new(role, Field<TextBox>("LoreWork").Text ?? "");
        }
        return new(Field<CheckBox>("DirectorOption").IsChecked == true, query);
    }

    private void CancelCurrentOperation(object? sender, RoutedEventArgs e) => currentOperation?.Cancel();
    private void CancelEditing(object? sender, RoutedEventArgs e) => Perform(EndEditing);

    private void EndEditing()
    {
        if (editingReply is null)
            return;
        editingReply = null;
        Field<TextBox>("Composer").Text = draftBeforeEditing;
        Field<CheckBox>("DirectorOption").IsChecked = directorBeforeEditing;
        Field<CheckBox>("DirectorOption").IsEnabled = true;
        Field<Button>("SendButton").Content = "发送";
        Field<Button>("CancelEditButton").IsVisible = false;
        draftBeforeEditing = null;
        ResetLoreOption();
    }

    private Control EditActions(int id, StoredMessage user, int replyId)
    {
        var edit = new Button { Content = "编辑", Classes = { "rowAction" } };
        var withdraw = new Button { Content = "撤回", Classes = { "rowAction" } };
        edit.Click += (_, _) => Perform(() =>
        {
            if (editingReply is not null)
                return;
            var composer = Field<TextBox>("Composer");
            draftBeforeEditing = composer.Text;
            directorBeforeEditing = Field<CheckBox>("DirectorOption").IsChecked == true;
            editingReply = replyId;
            composer.Text = user.Content;
            Field<CheckBox>("DirectorOption").IsChecked = user.Director;
            Field<CheckBox>("DirectorOption").IsEnabled = false;
            ResetLoreOption();
            Field<Button>("SendButton").Content = "保存并重发";
            Field<Button>("CancelEditButton").IsVisible = true;
            composer.Focus();
        });
        withdraw.Click += async (_, _) =>
        {
            if (busy || selected != id)
                return;
            var dialog = CreateDialog("撤回上一轮", out var content);
            content.Children.Add(new TextBlock { Text = "撤回这条发言及对应回复？", TextWrapping = TextWrapping.Wrap });
            var accept = new Button { Content = "确认撤回", IsDefault = true };
            accept.Click += (_, _) => dialog.CloseWithMotion(true);
            content.Children.Add(accept);
            if (await dialog.ShowDialog<bool>(this))
                Perform(() =>
                {
                    store!.WithdrawTurn(id, replyId);
                    EndEditing();
                    RefreshTranscript(id);
                    ScheduleTitle(id);
                });
        };
        return new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { edit, withdraw } };
    }

    private static void AddMessageSources(StackPanel panel, StoredMessage message)
    {
        if (message.Sources == "[]")
            return;
        foreach (var article in JsonSerializer.Deserialize<LoreArticle[]>(message.Sources) ?? [])
            panel.Children.Add(SourceLink(article.Title, article.Url));
    }

    private static Control SourceLink(string title, string url)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = $"{title} · 引自萌娘百科", TextWrapping = TextWrapping.Wrap },
            Classes = { "rowAction" }
        };
        ToolTip.SetTip(button, $"{url}\nCC BY-NC-SA 4.0");
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == MoegirlSearch.Host)
            button.Click += async (_, _) =>
            {
                try
                {
                    if (TopLevel.GetTopLevel(button) is { } window)
                        await window.Launcher.LaunchUriAsync(uri);
                }
                catch
                {
                    ToolTip.SetTip(button, $"无法打开浏览器。来源地址 {url}");
                }
            };
        return button;
    }

    private async void OpenStory(object? sender, RoutedEventArgs e)
    {
        if (busy || store is null || selected is not int id)
            return;
        try
        {
            var dialog = CreateDialog("故事与角色", out var content);
            var profile = store.ReadStoryProfile(id);
            var user = new TextBox { PlaceholderText = "你扮演的角色", Text = profile.UserCharacter, MaxLength = 100 };
            var setting = new TextBox { PlaceholderText = "故事背景", Text = profile.Setting, MaxLength = 1000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            var saveProfile = new Button { Content = "保存故事背景" };
            saveProfile.Click += (_, _) => Perform(() => store.SaveStoryProfile(id, new(user.Text ?? "", setting.Text ?? "")));
            content.Children.Add(user);
            content.Children.Add(setting);
            content.Children.Add(saveProfile);

            var roster = new StackPanel { Spacing = 6, Margin = new Thickness(0, 12, 0, 0) };
            var name = new TextBox { PlaceholderText = "角色名", MaxLength = 100 };
            var work = new TextBox { PlaceholderText = "作品名（查询时可选）", MaxLength = 80 };
            var notes = new TextBox { PlaceholderText = "角色设定、身份或口吻", MaxLength = 850, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            var block = new CheckBox { Content = "移出场景并禁止自动回归" };
            var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var notice = new Notice(feedback, feedback);
            string sourceUrl = "";

            void RefreshRoster()
            {
                roster.Children.Clear();
                var saved = store.ListCharacters(id);
                foreach (var character in saved)
                {
                    var select = new Button { Content = character.BlockReturn ? $"{character.Name}（禁止回归）" : character.Name };
                    select.Click += (_, _) =>
                    {
                        name.Text = character.Name;
                        notes.Text = character.Notes;
                        block.IsChecked = character.BlockReturn;
                        sourceUrl = character.SourceUrl;
                        notice.Show(character.SourceUrl, persistent: true);
                    };
                    roster.Children.Add(select);
                }
                var inferred = store.ReadMemoryCandidates(id)
                    .Where(item => item.SourceConversationId == id && item.Fact.Attribute is "state:presence" or "state:role")
                    .Select(item => item.Fact).GroupBy(fact => fact.Subject).Take(18);
                foreach (var group in inferred)
                {
                    if (saved.Any(character => character.Name == group.Key))
                        continue;
                    var select = new Button { Content = group.Key };
                    select.Click += (_, _) =>
                    {
                        name.Text = group.Key;
                        notes.Text = string.Join("\n", group.Select(fact => fact.Text));
                        block.IsChecked = false;
                        sourceUrl = "";
                        notice.Show("");
                    };
                    roster.Children.Add(select);
                }
            }

            var save = new Button { Content = "保存角色", Classes = { "primary" } };
            var remove = new Button { Content = "移除手工设定" };
            var lookup = new Button { Content = "查角色资料" };
            save.Click += (_, _) => Perform(() =>
            {
                store.SaveCharacter(id, new(name.Text ?? "", notes.Text ?? "", block.IsChecked == true, sourceUrl));
                RefreshRoster();
                notice.Show("已保存角色设定。");
            });
            remove.Click += (_, _) => Perform(() =>
            {
                store.RemoveCharacter(id, name.Text ?? "");
                sourceUrl = "";
                RefreshRoster();
                notice.Show("已移除手工设定。");
            });
            lookup.Click += async (_, _) =>
            {
                lookup.IsEnabled = false;
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                void CancelLookup(object? s, EventArgs args) => cancellation.Cancel();
                dialog.Closed += CancelLookup;
                try
                {
                    notice.Show("正在查询公开角色资料…", persistent: true);
                    using var wiki = new LoreSearchService();
                    var results = await wiki.SearchAsync(new(name.Text ?? "", work.Text ?? ""), cancellation.Token);
                    if (results.Count == 0)
                    {
                        notice.Show("未取得资料。可以继续补写角色设定。");
                        return;
                    }
                    var article = await ChooseArticleAsync(dialog, results, cancellation.Token);
                    if (article is null)
                    {
                        notice.Show("已取消选择。");
                        return;
                    }
                    // The extract stays in the preview. The user writes the story-specific setting.
                    name.Text = article.Title;
                    sourceUrl = article.Url;
                    notice.Show($"已选来源，填写需要保留的设定后点「保存角色」。\n{sourceUrl}", persistent: true);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error)
                {
                    notice.Show(error is InvalidOperationException ? error.Message : "资料查询失败。");
                }
                finally
                {
                    dialog.Closed -= CancelLookup;
                    lookup.IsEnabled = true;
                }
            };
            RefreshRoster();
            content.Children.Add(roster);
            content.Children.Add(name);
            content.Children.Add(work);
            content.Children.Add(notes);
            content.Children.Add(block);
            content.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { save, remove, lookup } });
            content.Children.Add(feedback);
            await dialog.ShowDialog(this);
        }
        catch (Exception error) { ShowError(error); }
    }

    private static async Task<LoreArticle?> ChooseArticleAsync(Window owner, IReadOnlyList<LoreArticle> results, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dialog = CreateDialog("选择原作资料", out var content);
        foreach (var article in results)
        {
            content.Children.Add(SourceLink(article.Title, article.Url));
            content.Children.Add(new SelectableTextBlock { Text = article.Extract, TextWrapping = TextWrapping.Wrap });
            var use = new Button { Content = "使用此条资料" };
            use.Click += (_, _) => dialog.CloseWithMotion(article);
            content.Children.Add(use);
        }
        var cancel = new Button { Content = "跳过资料" };
        cancel.Click += (_, _) => dialog.CloseWithMotion();
        content.Children.Add(cancel);
        using var registration = ct.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => dialog.Close()));
        return await dialog.ShowDialog<LoreArticle?>(owner);
    }

    private static MotionDialog CreateDialog(string title, out StackPanel content)
    {
        content = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        var window = new MotionDialog
        {
            Title = title, Width = 480, MaxHeight = 620, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
            Content = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
        };
        window.Classes.Add("storyDialog");
        return window;
    }

    private sealed class MotionDialog : Window
    {
        private bool closing;
        private bool committingClose;
        private bool closed;

        public MotionDialog()
        {
            AddPressFeedback(this);
            Opened += (_, _) => FadeSlide((Control)Content!, 160, 8);
            Closed += (_, _) => closed = true;
            KeyDown += (_, args) =>
            {
                if (args.Key != Avalonia.Input.Key.Escape || args.Handled)
                    return;
                args.Handled = true;
                CloseWithMotion();
            };
        }

        public void CloseWithMotion(object? result = null)
        {
            if (closing)
                return;
            closing = true;
            var body = (Control)Content!;
            body.IsEnabled = false;
            FadeSlide(body, 120, 0, startOpacity: body.Opacity, completed: () =>
            {
                if (!closed)
                {
                    committingClose = true;
                    Close(result);
                }
            }, endOpacity: 0);
        }

        protected override void OnClosing(WindowClosingEventArgs args)
        {
            base.OnClosing(args);
            if (args.Cancel || args.IsProgrammatic || committingClose ||
                args.CloseReason != WindowCloseReason.WindowClosing || !MotionPreferences.Allowed)
                return;
            args.Cancel = true;
            CloseWithMotion();
        }
    }

    private sealed class InteractiveLoreSearch(Window owner, ILoreSearch wiki) : ILoreSearch
    {
        public string? ResultNotice { get; private set; }

        public async Task<IReadOnlyList<LoreArticle>> SearchAsync(LoreQuery query, CancellationToken ct)
        {
            IReadOnlyList<LoreArticle> results;
            try
            {
                results = await wiki.SearchAsync(query, ct);
            }
            catch (InvalidOperationException error)
            {
                ResultNotice = error.Message + " 本轮继续使用现有故事。";
                return [];
            }
            ct.ThrowIfCancellationRequested();
            if (results.Count > 1)
            {
                var selected = await ChooseArticleAsync(owner, results, ct);
                if (selected is not null)
                    return [selected];
                ResultNotice = "已跳过网页资料，回复基于现有故事。";
                return [];
            }
            if (results.Count == 0)
                ResultNotice = "未取得网页资料，回复基于现有故事。";
            return results;
        }
    }
}
