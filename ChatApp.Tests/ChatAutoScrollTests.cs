using ChatApp.Core.Models;
using ChatApp.Core.Services;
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

    private sealed class ImmediateChatService : IChatService
    {
        public Task<Message> SendAsync(int conversationId, string userText,
            IProgress<string>? streamingProgress = null, CancellationToken ct = default)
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
            IProgress<string>? streamingProgress = null, CancellationToken ct = default) =>
            SendAsync(conversationId, string.Empty, streamingProgress, ct);

        public Task<Message> GreetAsync(int conversationId, CancellationToken ct = default) =>
            SendAsync(conversationId, string.Empty, null, ct);
    }

    private sealed class NoopNavigation : INavigation
    {
        public Task OpenChatForRoleAsync(Role role) => Task.CompletedTask;
        public Task OpenConversationAsync(int conversationId) => Task.CompletedTask;
        public void CloseConversationIfOpen(int conversationId) { }
        public Task OpenNewGroupChatAsync(IReadOnlyList<Role> members, string title, string? avatar = null) =>
            Task.CompletedTask;
        public void Navigate(string pageKey) { }
        public Task RevealKnowledgeDocumentAsync(int documentId) => Task.CompletedTask;
        public Task OpenMemoryManagementAsync() => Task.CompletedTask;
    }
}
