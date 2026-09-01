using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.UI.Services;
using ChatApp.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public sealed class ChatAutoScrollTests
{
    [Fact]
    public async Task CompletedPrivateReplyRequestsScrollToLatestMessage()
    {
        var viewModel = new ChatViewModel(
            new ImmediateChatService(),
            null!,
            null!,
            null!,
            null!,
            null!,
            new NoopNavigation(),
            NullLogger<ChatViewModel>.Instance)
        {
            Conversation = new Conversation { Id = 7, RoleId = 3, Type = ConversationType.Private },
            Role = new Role { Id = 3, Name = "凯尔希", Avatar = "K" },
            InputText = "继续"
        };
        var requestCount = 0;
        viewModel.ScrollToLatestRequested += (_, _) => requestCount++;

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(1, requestCount);
        Assert.Equal("回复完成", viewModel.Messages[^1].Content);
    }

    [Fact]
    public async Task PrivateSendPassesSceneConfirmationCallbackToOrchestrator()
    {
        var dialogs = new MemoryDialogService(confirmResult: true);
        var chat = new ConfirmingChatService();
        var navigation = new NoopNavigation();
        var viewModel = new ChatViewModel(
            chat,
            null!,
            null!,
            null!,
            null!,
            dialogs,
            navigation,
            NullLogger<ChatViewModel>.Instance)
        {
            Conversation = new Conversation { Id = 7, RoleId = 3, Type = ConversationType.Private },
            Role = new Role { Id = 3, Name = "凯尔希", Avatar = "K" },
            InputText = "（阿米娅走进来）"
        };

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(chat.CallbackInvoked);
        Assert.True(dialogs.ConfirmRequested);
        Assert.Equal(99, navigation.OpenedConversationId);
    }

    [Fact]
    public async Task PrivateSceneConfirmationRejectedDoesNotOpenNewSession()
    {
        var dialogs = new MemoryDialogService(confirmResult: false);
        var chat = new ConfirmingChatService();
        var navigation = new NoopNavigation();
        var viewModel = new ChatViewModel(
            chat,
            null!,
            null!,
            null!,
            null!,
            dialogs,
            navigation,
            NullLogger<ChatViewModel>.Instance)
        {
            Conversation = new Conversation { Id = 7, RoleId = 3, Type = ConversationType.Private },
            Role = new Role { Id = 3, Name = "凯尔希", Avatar = "K" },
            InputText = "（阿米娅走进来）"
        };

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(chat.CallbackInvoked);
        Assert.True(dialogs.ConfirmRequested);
        Assert.Null(navigation.OpenedConversationId);
    }

    [Fact]
    public async Task PrivateSendPassesTimeAdvanceConfirmationCallbackToOrchestrator()
    {
        var dialogs = new MemoryDialogService(confirmResult: true);
        var chat = new TimeConfirmingChatService();
        var viewModel = new ChatViewModel(
            chat,
            null!,
            null!,
            null!,
            null!,
            dialogs,
            new NoopNavigation(),
            NullLogger<ChatViewModel>.Instance)
        {
            Conversation = new Conversation { Id = 7, RoleId = 3, Type = ConversationType.Private },
            Role = new Role { Id = 3, Name = "凯尔希", Avatar = "K" },
            InputText = "继续"
        };

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(chat.CallbackInvoked);
        Assert.True(dialogs.ConfirmRequested);
    }

    [Fact]
    public async Task PrivateRegeneratePassesTimeAdvanceConfirmationCallbackToOrchestrator()
    {
        var dialogs = new MemoryDialogService(confirmResult: true);
        var chat = new TimeConfirmingChatService();
        var viewModel = new ChatViewModel(
            chat,
            null!,
            null!,
            null!,
            null!,
            dialogs,
            new NoopNavigation(),
            NullLogger<ChatViewModel>.Instance)
        {
            Conversation = new Conversation { Id = 7, RoleId = 3, Type = ConversationType.Private },
            Role = new Role { Id = 3, Name = "凯尔希", Avatar = "K" }
        };
        viewModel.Messages.Add(new ChatBubbleViewModel
        {
            Author = MessageAuthor.Assistant,
            Content = "旧回复"
        });

        await viewModel.RegenerateCommand.ExecuteAsync(null);

        Assert.True(chat.CallbackInvoked);
        Assert.True(dialogs.ConfirmRequested);
    }


    private sealed class ImmediateChatService : IChatService
    {
        public Task<Message> SendAsync(int conversationId, string userText,
            IProgress<string>? streamingProgress = null, CancellationToken ct = default,
            Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
            Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null)
        {
            return Task.FromResult(new Message
            {
                Id = 11,
                ConversationId = conversationId,
                RoleId = 3,
                Author = MessageAuthor.Assistant,
                Content = "回复完成"
            });
        }

        public Task<Message> RegenerateAsync(int conversationId,
            IProgress<string>? streamingProgress = null, CancellationToken ct = default,
            Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
            Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null) =>
            SendAsync(conversationId, string.Empty, streamingProgress, ct,
                confirmSceneOpenAsync, confirmTimeAdvanceAsync);

        public Task<Message> GreetAsync(int conversationId, CancellationToken ct = default) =>
            SendAsync(conversationId, string.Empty, null, ct);
    }

    private sealed class NoopNavigation : INavigation
    {
        public int? OpenedConversationId { get; private set; }

        public Task OpenChatForRoleAsync(Role role) => Task.CompletedTask;

        public Task OpenConversationAsync(int conversationId)
        {
            OpenedConversationId = conversationId;
            return Task.CompletedTask;
        }

        public void CloseConversationIfOpen(int conversationId) { }
        public Task OpenNewGroupChatAsync(IReadOnlyList<Role> members, string title, string? avatar = null) =>
            Task.CompletedTask;
        public void Navigate(string pageKey) { }
        public Task RevealKnowledgeDocumentAsync(int documentId) => Task.CompletedTask;
        public Task OpenMemoryManagementAsync() => Task.CompletedTask;
    }

    private sealed class ConfirmingChatService : IChatService
    {
        public bool CallbackInvoked { get; private set; }

        public async Task<Message> SendAsync(
            int conversationId,
            string userText,
            IProgress<string>? streamingProgress = null,
            CancellationToken ct = default,
            Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
            Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null)
        {
            var confirmed = true;
            if (confirmSceneOpenAsync is not null)
            {
                CallbackInvoked = true;
                confirmed = await confirmSceneOpenAsync(
                    new SceneOpenProposal("进入临时场景？", "是否进入？", new[] { "阿米娅" }, "会议室", "会议"),
                    ct);
            }

            return new Message
            {
                ConversationId = conversationId,
                RoleId = 3,
                Author = MessageAuthor.Assistant,
                Content = confirmed ? "（阿米娅加入了对话。）" : "继续原私聊。",
                NavigateToConversationId = confirmed ? 99 : null
            };
        }

        public Task<Message> RegenerateAsync(int conversationId,
            IProgress<string>? streamingProgress = null, CancellationToken ct = default,
            Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
            Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null) =>
            SendAsync(conversationId, string.Empty, streamingProgress, ct,
                confirmSceneOpenAsync, confirmTimeAdvanceAsync);

        public Task<Message> GreetAsync(int conversationId, CancellationToken ct = default) =>
            SendAsync(conversationId, string.Empty, null, ct);
    }

    private sealed class TimeConfirmingChatService : IChatService
    {
        public bool CallbackInvoked { get; private set; }

        public async Task<Message> SendAsync(
            int conversationId,
            string userText,
            IProgress<string>? streamingProgress = null,
            CancellationToken ct = default,
            Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
            Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null)
        {
            if (confirmTimeAdvanceAsync is not null)
            {
                CallbackInvoked = true;
                await confirmTimeAdvanceAsync(
                    new NarrativeTimeAdvanceProposal(
                        0, NarrativePeriod.AM, 540,
                        0, NarrativePeriod.PM, 1080,
                        "AI角色以工作结束推进时间",
                        NarrativeTimeAdvanceSource.Assistant),
                    ct);
            }

            return new Message
            {
                ConversationId = conversationId,
                RoleId = 3,
                Author = MessageAuthor.Assistant,
                Content = "工作结束。"
            };
        }

        public Task<Message> RegenerateAsync(int conversationId,
            IProgress<string>? streamingProgress = null, CancellationToken ct = default,
            Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
            Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null) =>
            SendAsync(conversationId, string.Empty, streamingProgress, ct,
                confirmSceneOpenAsync, confirmTimeAdvanceAsync);

        public Task<Message> GreetAsync(int conversationId, CancellationToken ct = default) =>
            SendAsync(conversationId, string.Empty, null, ct);
    }

    private sealed class MemoryDialogService : IDialogService
    {
        private readonly bool _confirmResult;
        public bool ConfirmRequested { get; private set; }

        public MemoryDialogService(bool confirmResult) => _confirmResult = confirmResult;

        public Task<bool> ConfirmAsync(string message, string title)
        {
            ConfirmRequested = true;
            return Task.FromResult(_confirmResult);
        }

        public Task<string?> PickFileAsync() => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<string>> PickFilesAsync() =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<string>> PickFoldersAsync() =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task ShowErrorAsync(string message, string title = "错误") => Task.CompletedTask;
        public Task<(bool confirmed, string text)> PromptAsync(
            string prompt, string defaultValue = "", string title = "输入") =>
            Task.FromResult((false, string.Empty));
        public Task<(bool confirmed, int? value)> SelectAsync(
            string prompt, IEnumerable<(string label, int? value)> options, string title = "选择") =>
            Task.FromResult((false, (int?)null));
        public Task<DeleteGroupChoice?> ConfirmDeleteGroupAsync(string message, string title) =>
            Task.FromResult<DeleteGroupChoice?>(null);
    }
}
