using System.Runtime.CompilerServices;
using System.Reflection;
using System.Text.Json;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

[Collection("Suggested reply model runtime")]
public sealed partial class SceneEntryOrderingTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ProposalOrBufferedDraftWaitsForConfirmationBeforeAnySceneReply(bool proactive, bool accept)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        var director = new EntryDirector(fixture.Guest, proactive);
        const string draft = "（凯尔希看向站在门旁的阿米娅。）\n\"眼前这份材料可以一起核对。\"";
        const string final = "（凯尔希重新整理眼前的材料。）\n\"我会先核对手头的信息，尚未确定的内容暂时保留。\"";
        var model = new ScriptedChat(final, proactive ? null : [draft, final]);
        using var modelScope = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        var group = fixture.CreateGroup(director, new ScriptedChat("“我先核对自己手头的材料，再说明已知的部分。”"));
        using var services = new ServiceCollection()
            .AddSingleton<IStoryRuntimeService>(fixture.Runtime)
            .AddSingleton<ISceneDirectorService>(director).AddSingleton<ISceneLifecycleService>(fixture.Lifecycle)
            .AddSingleton<IGroupChatService>(group).BuildServiceProvider();
        var chat = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);
        var visible = new List<string>();
        var checks = 0;
        var answer = await chat.SendAsync(fixture.Parent.Id, "请承接我们刚才尚未完成的事务。",
            new InlineProgress<string>(visible.Add), confirmSceneOpenAsync: async (_, _) =>
            {
                checks++;
                Assert.Empty(visible);
                Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Parent.Id), m => m.Author == MessageAuthor.Assistant);
                Assert.Null(await fixture.Lifecycle.FindActiveForParentAsync(fixture.Parent.Id));
                await Task.Yield();
                return accept;
            });
        Assert.Equal(1, checks);
        var savedPrivate = await fixture.History.GetMessagesAsync(fixture.Parent.Id);
        Assert.DoesNotContain(savedPrivate, m => m.Content == draft);
        if (accept)
        {
            Assert.Empty(visible);
            Assert.NotNull(answer.NavigateToConversationId);
            var messages = await fixture.History.GetMessagesAsync(answer.NavigateToConversationId!.Value);
            Assert.Equal(2, messages.Count(m => m.Author == MessageAuthor.Assistant));
            Assert.DoesNotContain(messages, m => m.Content == draft);
        }
        else
        {
            Assert.Null(answer.NavigateToConversationId);
            Assert.Null(await fixture.Lifecycle.FindActiveForParentAsync(fixture.Parent.Id));
            Assert.Equal(final, Assert.Single(visible));
            Assert.Equal(final, Assert.Single(savedPrivate, m => m.Author == MessageAuthor.Assistant).Content);
            AssertDeclinedSceneContinuation(model.SystemPrompts.Last() + "\n" + model.UserInputs.Last());
        }
    }

    [Fact]
    public async Task CancelingPendingProposalCreatesNoSceneOrAssistantMessage()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        var director = new EntryDirector(fixture.Guest, true);
        var group = fixture.CreateGroup(director, new ScriptedChat("should not run"));
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime).AddSingleton<ISceneDirectorService>(director)
            .AddSingleton<ISceneLifecycleService>(fixture.Lifecycle).AddSingleton<IGroupChatService>(group).BuildServiceProvider();
        var chat = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);
        await Assert.ThrowsAsync<OperationCanceledException>(() => chat.SendAsync(fixture.Parent.Id, "嗯",
            confirmSceneOpenAsync: (_, _) => throw new OperationCanceledException()));
        Assert.Null(await fixture.Lifecycle.FindActiveForParentAsync(fixture.Parent.Id));
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Parent.Id), m => m.Author == MessageAuthor.Assistant);
    }

    [Theory]
    [InlineData(true, "正在核对材料，需要另一位本人确认", true)]
    [InlineData(false, "正在核对材料，需要另一位本人确认", false)]
    [InlineData(true, "不存在于当前对话的动机", false)]
    public async Task AutonomousProposalNeedsBoundIdentityAndAnExactCurrentContextCue(bool bound, string cue, bool expected)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var group = await fixture.Knowledge.CreateGroupAsync("当前角色资料");
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Main.Id, [group.Id]);
        if (bound) await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Guest.Id, [group.Id]);
        await fixture.History.AddMessageAsync(new Message { ConversationId = fixture.Parent.Id, RoleId = fixture.Main.Id,
            Author = MessageAuthor.Assistant, Content = "正在核对材料，需要另一位本人确认。", SpeakerNameSnapshot = fixture.Main.Name });
        var model = new ProposalModel(System.Text.Json.JsonSerializer.Serialize(new {
            propose = true, names = new[] { fixture.Guest.Name }, contextEvidence = cue, sceneName = "材料核对" }));
        var director = fixture.CreateRealDirector(model);
        var before = (await fixture.Roles.GetAllIncludingHiddenAsync()).Count;
        var plan = await director.ProposePrivateAsync(fixture.Parent, fixture.Main, "嗯");
        Assert.Equal(expected, plan is not null);
        if (plan is not null)
        {
            Assert.Equal("proposal", plan.DecisionSource);
            Assert.Equal(fixture.Guest.Id, Assert.Single(plan.EnteringRoles).ExistingRoleId);
            Assert.Equal(SceneRoutingAction.OpenAutoScene, plan.Routing);
        }
        Assert.Equal(before, (await fixture.Roles.GetAllIncludingHiddenAsync()).Count);
    }

    private sealed class ProposalModel(string response) : IChatCompletionService
    {
        public int Calls { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Assert.StartsWith("[下一步场景提议]", h[0].Content);
            Assert.Contains("最新输入：", h[1].Content);
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant, response)]);
        }
        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class ZeroEmbedding : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) => Task.FromResult(new[] { 0f, 0f });
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0f, 0f }).ToArray());
    }

    [Fact]
    public async Task ASceneThatEndsInItsFirstTurnNavigatesToTheParentInsteadOfADeletedScene()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        var director = new EntryDirector(fixture.Guest, true, closeAfterReply: true);
        var group = fixture.CreateGroup(director, new ScriptedChat("“我先走了，回头再聊。”"));
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime)
            .AddSingleton<ISceneDirectorService>(director).AddSingleton<ISceneLifecycleService>(fixture.Lifecycle)
            .AddSingleton<IGroupChatService>(group).BuildServiceProvider();
        var chat = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);
        var result = await chat.SendAsync(fixture.Parent.Id, "请继续处理我们眼前的事情。",
            confirmSceneOpenAsync: (_, _) => Task.FromResult(true));
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Null(await fixture.Lifecycle.FindActiveForParentAsync(fixture.Parent.Id));
        Assert.NotNull(await fixture.History.GetConversationAsync(result.NavigateToConversationId!.Value));
    }

    [Fact]
    public async Task AShortContinuationDoesNotReofferARecentlyDeclinedInvitation()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var group = await fixture.Knowledge.CreateGroupAsync("当前资料");
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Main.Id, [group.Id]);
        await fixture.History.AddMessageAsync(new Message { ConversationId = fixture.Parent.Id, RoleId = fixture.Main.Id,
            Author = MessageAuthor.System, Content = SceneDirectorService.DeclinedSceneNotice });
        var director = fixture.CreateRealDirector(new ProposalModel("not called"));
        Assert.Null(await director.ProposePrivateAsync(fixture.Parent, fixture.Main, "嗯"));
    }

    [Theory]
    [InlineData(MessageAuthor.User, false, true)]
    [InlineData(MessageAuthor.Assistant, false, false)]
    [InlineData(MessageAuthor.User, true, false)]
    public async Task OnlyANewUserRequestAfterTheLastRefusalResetsSuggestionCooldown(
        MessageAuthor changedBy, bool declinedAgain, bool expected)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var group = await fixture.Knowledge.CreateGroupAsync("当前资料");
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Main.Id, [group.Id]);
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Guest.Id, [group.Id]);
        async Task AddAsync(MessageAuthor author, string content)
        {
            await fixture.History.AddMessageAsync(new Message { ConversationId = fixture.Parent.Id,
                RoleId = fixture.Main.Id, Author = author, Content = content });
        }
        await AddAsync(MessageAuthor.System, SceneDirectorService.DeclinedSceneNotice);
        const string newRequest = "现在换个事务，正在核对材料，需要另一位本人确认。";
        await AddAsync(changedBy, newRequest);
        if (declinedAgain) await AddAsync(MessageAuthor.System, SceneDirectorService.DeclinedSceneNotice);
        await AddAsync(MessageAuthor.User, "嗯");
        var model = new ProposalModel(System.Text.Json.JsonSerializer.Serialize(new
        {
            propose = true, names = new[] { fixture.Guest.Name }, contextEvidence = newRequest, sceneName = "材料核对"
        }));

        var proposal = await fixture.CreateRealDirector(model).ProposePrivateAsync(fixture.Parent, fixture.Main, "嗯");

        Assert.Equal(expected, proposal is not null);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ARefusedPremiseCannotBeReusedAfterALongerContinuationButANewRequestCan(
        bool activeScene, bool hasNewRequest)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var invited = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var group = await fixture.Knowledge.CreateGroupAsync("当前资料");
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Main.Id, [group.Id]);
        await fixture.Roles.SetKnowledgeGroupIdsAsync(invited.Id, [group.Id]);
        var conversation = activeScene ? fixture.Scene : fixture.Parent;
        const string oldRequest = "交接材料还需要另一位本人确认。";
        const string continuation = "好，我们先自己整理已有资料。";
        const string newRequest = "现在换一件事，需要华法琳本人说明这一项。";
        foreach (var (author, text) in new[]
        {
            (MessageAuthor.User, oldRequest),
            (MessageAuthor.System, SceneDirectorService.DeclinedSceneNotice),
            (MessageAuthor.Assistant, oldRequest),
            (MessageAuthor.User, hasNewRequest ? newRequest : continuation)
        })
            await fixture.History.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id, Author = author, Content = text
            });
        var model = new ProposalModel(System.Text.Json.JsonSerializer.Serialize(new
        {
            propose = true, names = new[] { invited.Name },
            contextEvidence = hasNewRequest ? newRequest : oldRequest, sceneName = "材料核对"
        }));
        var director = fixture.CreateRealDirector(model);

        var proposal = activeScene
            ? await director.ProposeSceneAsync(conversation, "嗯")
            : await director.ProposePrivateAsync(conversation, fixture.Main, "嗯");

        Assert.Equal(hasNewRequest, proposal is not null);
        Assert.Equal(1, model.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationDuringIndexingAfterCommittedClosureKeepsTheParentNavigation(bool proactive)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        fixture.Config.EnableMemory = true;
        using var cts = new CancellationTokenSource();
        var director = new EntryDirector(fixture.Guest, proactive, closeAfterReply: true);
        var group = fixture.CreateGroup(director, new ScriptedChat("“我先走了，回头再聊。”"),
            new NoMemory(() => cts.Cancel()));
        var model = new ScriptedChat("（凯尔希看向站在门旁的阿米娅。）\n“眼前这份材料可以一起核对。”");
        using var modelScope = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime)
            .AddSingleton<ISceneDirectorService>(director).AddSingleton<ISceneLifecycleService>(fixture.Lifecycle)
            .AddSingleton<IGroupChatService>(group).BuildServiceProvider();
        var chat = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);

        var result = await chat.SendAsync(fixture.Parent.Id, "请继续处理我们眼前的事情。", ct: cts.Token,
            confirmSceneOpenAsync: (_, _) => Task.FromResult(true));

        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Null(await fixture.Lifecycle.FindActiveForParentAsync(fixture.Parent.Id));
        Assert.NotNull(await fixture.History.GetConversationAsync(result.NavigateToConversationId!.Value));
        Assert.Contains(await fixture.History.GetMessagesAsync(fixture.Parent.Id), message =>
            message.Author == MessageAuthor.Assistant && message.Content == result.Content);
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    public async Task ActiveSceneProposalFiltersPresentMembersAndStillRequiresBoundIdentityAndCurrentCue(
        bool bound, bool currentCue, bool onlyPresentMembers, bool expected)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var group = await fixture.Knowledge.CreateGroupAsync("本轮资料");
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Main.Id, [group.Id]);
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Guest.Id, [group.Id]);
        if (bound) await fixture.Roles.SetKnowledgeGroupIdsAsync(third.Id, [group.Id]);
        const string cue = "这份材料需要另一位本人确认";
        await fixture.History.AddMessageAsync(new Message { ConversationId = fixture.Scene.Id,
            Author = MessageAuthor.User, Content = cue + "。" });
        var model = new ProposalModel(System.Text.Json.JsonSerializer.Serialize(new
        {
            propose = true,
            names = onlyPresentMembers ? new[] { fixture.Main.Name, fixture.Guest.Name }
                : new[] { fixture.Guest.Name, third.Name },
            contextEvidence = currentCue ? cue : "不在当前对话里的理由",
            sceneName = "材料讨论"
        }));
        var director = fixture.CreateRealDirector(model);

        var plan = await director.ProposeSceneAsync(fixture.Scene, "嗯");

        Assert.Equal(expected, plan is not null);
        if (plan is not null)
        {
            Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
            Assert.Equal(third.Id, Assert.Single(plan.EnteringRoles).ExistingRoleId);
            Assert.Equal(fixture.Scene.SceneLocation, plan.Location);
            Assert.Empty(plan.LeavingRoleIds);
        }
        Assert.Equal(2, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Count);
        Assert.Null(await director.ProposeSceneAsync(new Conversation
        {
            Id = fixture.Scene.Id, Type = ConversationType.Group, Origin = ConversationOrigin.Manual
        }, "嗯"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActiveSceneInvitesBeforeGenerationAndDeclinedInvitationsStayQuietOnTheNextAcknowledgment(bool accept)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var knowledgeGroup = await fixture.Knowledge.CreateGroupAsync("本轮资料");
        foreach (var role in new[] { fixture.Main, fixture.Guest, third })
            await fixture.Roles.SetKnowledgeGroupIdsAsync(role.Id, [knowledgeGroup.Id]);
        const string cue = "这份材料需要另一位本人确认";
        await fixture.History.AddMessageAsync(new Message { ConversationId = fixture.Scene.Id,
            Author = MessageAuthor.User, Content = cue + "。" });
        var model = new ProposalModel(System.Text.Json.JsonSerializer.Serialize(new
        {
            propose = true, names = new[] { third.Name }, contextEvidence = cue, sceneName = "材料讨论"
        }));
        const string reply = "（她停顿片刻，整理了一下自己的思路。）\n“我会先说明目前能够确认的部分，尚未明确的内容先保留，不把推测当成事实。接下来可以继续梳理眼前的问题，逐一说清有哪些内容需要本人回应。如果还缺少确定的信息，我会直接说明，这样继续交流时就不会把不同人的说法混在一起，也能保持当前讨论的连续性。”";
        var chat = new ScriptedChat(reply);
        var service = fixture.CreateGroup(fixture.CreateRealDirector(model), chat);
        var events = new List<GroupChatEvent>();
        var confirmations = 0;
        async Task<bool> ConfirmAsync(SceneOpenProposal proposal, CancellationToken ct)
        {
            confirmations++;
            Assert.Equal(new[] { third.Name }, proposal.EnteringRoleNames);
            Assert.Empty(chat.SystemPrompts);
            Assert.Empty(events.OfType<SpeakerStarted>());
            Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id),
                message => message.Author == MessageAuthor.Assistant);
            Assert.DoesNotContain(await fixture.History.GetMembersAsync(fixture.Scene.Id), member => member.RoleId == third.Id);
            return accept;
        }

        var result = await service.SendAsync(fixture.Scene.Id, "嗯", new InlineProgress<GroupChatEvent>(events.Add),
            confirmSceneOpenAsync: ConfirmAsync);

        Assert.Equal(1, confirmations);
        Assert.Equal(1, model.Calls);
        Assert.Equal(accept, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Any(member => member.RoleId == third.Id));
        Assert.Equal(accept, result.Messages.Any(message => message.RoleId == third.Id));
        Assert.Equal(result.Messages.Count, result.Messages.Select(message => message.RoleId).Distinct().Count());
        Assert.All(result.Messages, message => Assert.Equal(reply, message.Content));
        if (accept)
        {
            Assert.Equal(third.Id, result.Messages[0].RoleId);
            Assert.All(chat.SystemPrompts, prompt => Assert.Contains(third.Name, prompt));
        }
        else
        {
            await service.SendAsync(fixture.Scene.Id, "好", confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });
            Assert.Equal(1, confirmations);
            Assert.Equal(1, model.Calls);
        }
    }

    [Fact]
    public async Task WaitingForADeclinedParticipantDoesNotRegenerateOrAdmitThemInThisOrTheFollowingTurn()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var invited = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var knowledgeGroup = await fixture.Knowledge.CreateGroupAsync("当前资料");
        foreach (var role in new[] { fixture.Main, fixture.Guest, invited })
            await fixture.Roles.SetKnowledgeGroupIdsAsync(role.Id, [knowledgeGroup.Id]);
        const string request = "这份材料需要另一位本人确认。";
        var proposal = new ProposalModel(System.Text.Json.JsonSerializer.Serialize(new
        {
            propose = true, names = new[] { invited.Name }, contextEvidence = request, sceneName = "材料核对"
        }));
        const string reply = "（她把自己手边的纸张理齐，停在尚未明确的问题旁。）\n“棕卡那边等华法琳本人到场再动，不碰。眼下我先整理自己已有的资料，将能够说明的内容和仍待确认的事项分开；不把尚未发生的核对说成已经完成，也不替别人的部分作结论。之后可以从目前明确的内容继续讨论，遇到没有可靠答案的问题就暂时保留。”";
        var chat = new ScriptedChat(reply);
        var service = fixture.CreateGroup(fixture.CreateRealDirector(proposal), chat);
        var confirmations = 0;
        Task<bool> DeclineAsync(SceneOpenProposal _, CancellationToken ct)
        {
            confirmations++;
            return Task.FromResult(false);
        }

        var first = await service.SendAsync(fixture.Scene.Id, request, confirmSceneOpenAsync: DeclineAsync);
        var followup = await service.SendAsync(fixture.Scene.Id, "好，我们先自己整理已有资料。",
            confirmSceneOpenAsync: DeclineAsync);

        Assert.Equal(1, confirmations);
        Assert.Equal(first.Messages.Count + followup.Messages.Count, chat.SystemPrompts.Count);
        Assert.All(first.Messages.Concat(followup.Messages), message => Assert.Equal(reply, message.Content));
        Assert.DoesNotContain(await fixture.History.GetMembersAsync(fixture.Scene.Id), member => member.RoleId == invited.Id);
        Assert.DoesNotContain(first.Messages.Concat(followup.Messages), message => message.RoleId == invited.Id);
    }

    [Fact]
    public async Task CancellingAnActiveSceneInvitationKeepsMembershipAndPublishesNoReply()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var invited = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var group = await fixture.Knowledge.CreateGroupAsync("当前资料");
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Main.Id, [group.Id]);
        await fixture.Roles.SetKnowledgeGroupIdsAsync(invited.Id, [group.Id]);
        const string request = "这份材料需要另一位本人确认。";
        var model = new ProposalModel(System.Text.Json.JsonSerializer.Serialize(new
        {
            propose = true, names = new[] { invited.Name }, contextEvidence = request, sceneName = "材料核对"
        }));
        var chat = new ScriptedChat("must not generate");
        var service = fixture.CreateGroup(fixture.CreateRealDirector(model), chat);
        var events = new List<GroupChatEvent>();
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SendAsync(fixture.Scene.Id, request,
            new InlineProgress<GroupChatEvent>(events.Add), ct: cts.Token, confirmSceneOpenAsync: (_, _) =>
            {
                cts.Cancel();
                cts.Token.ThrowIfCancellationRequested();
                return Task.FromResult(true);
            }));

        Assert.Equal(1, model.Calls);
        Assert.Empty(chat.SystemPrompts);
        Assert.Empty(events.OfType<SpeakerStarted>());
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id),
            message => message.Author == MessageAuthor.Assistant);
        Assert.DoesNotContain(await fixture.History.GetMembersAsync(fixture.Scene.Id), member => member.RoleId == invited.Id);
        Assert.Equal(fixture.Scene.Id, (await fixture.Lifecycle.FindActiveForParentAsync(fixture.Parent.Id))?.Id);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(false, null)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(true, null)]
    public async Task OnlyAnExplicitDeclineRecordsOneNoticeAndStopsAnOldInvitationOnTheNextTurn(
        bool fromAssistantDraft, bool? accept)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.EnableKnowledge = true;
        var invited = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var knowledgeGroup = await fixture.Knowledge.CreateGroupAsync("当前资料");
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Main.Id, [knowledgeGroup.Id]);
        await fixture.Roles.SetKnowledgeGroupIdsAsync(invited.Id, [knowledgeGroup.Id]);
        const string request = "这份材料需要另一位本人确认。";
        const string reply = "（她停顿片刻，整理了一下自己的思路。）\n“我会先说明目前能够确认的部分，尚未明确的内容先保留，不把推测当成事实。接下来可以继续梳理眼前的问题，逐一说清有哪些内容需要本人回应。如果还缺少确定的信息，我会直接说明，这样继续交流时就不会把不同人的说法混在一起，也能保持当前讨论的连续性。”";
        var model = new ProposalModel(System.Text.Json.JsonSerializer.Serialize(new
        {
            propose = true, names = new[] { invited.Name }, contextEvidence = request, sceneName = "材料核对"
        }));
        var director = new DeferredEntryDirector(fixture.CreateRealDirector(model), invited, fromAssistantDraft);
        var replies = Enumerable.Repeat(reply, 8).ToArray();
        if (fromAssistantDraft) replies[0] = "（她轻轻拉开门。）\n“入场草稿。”[[scene-change]]";
        var chat = new ScriptedChat(reply, replies);
        var service = fixture.CreateGroup(director, chat);
        var confirmations = 0;

        await service.SendAsync(fixture.Scene.Id, request, confirmSceneOpenAsync: accept.HasValue ? (_, _) =>
        {
            confirmations++;
            return Task.FromResult(accept.Value);
        } : null);

        var notices = (await fixture.History.GetMessagesAsync(fixture.Scene.Id)).Where(message =>
            message.Author == MessageAuthor.System && ReplyRuntimeContext.IsDeclinedNotice(message.Content)).ToList();
        Assert.Equal(accept == false ? 1 : 0, notices.Count);
        Assert.All(notices, notice => Assert.NotNull(notice.DialogueTurnId));
        Assert.Equal(accept.HasValue ? 1 : 0, confirmations);
        Assert.Equal(0, model.Calls);
        if (accept == false)
        {
            AssertDeclinedSceneContinuation(chat.SystemPrompts.Last() + "\n" + chat.UserInputs.Last());
            await service.SendAsync(fixture.Scene.Id, "嗯", confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });
            Assert.Equal(1, confirmations);
            Assert.Equal(0, model.Calls);
            Assert.Single(await fixture.History.GetMessagesAsync(fixture.Scene.Id), message =>
                message.Author == MessageAuthor.System && ReplyRuntimeContext.IsDeclinedNotice(message.Content));
        }
        Assert.Equal(accept == true, (await fixture.History.GetMembersAsync(fixture.Scene.Id))
            .Any(member => member.RoleId == invited.Id));
    }

    private sealed class DeferredEntryDirector(ISceneDirectorService actual, Role invited, bool fromAssistant) : ISceneDirectorService
    {
        private bool initialProposalSkipped;
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneTurnPlan?> ProposeSceneAsync(Conversation c, string t, CancellationToken ct = default)
        {
            if (fromAssistant && !initialProposalSkipped)
            {
                initialProposalSkipped = true;
                return Task.FromResult<SceneTurnPlan?>(null);
            }
            return actual.ProposeSceneAsync(c, t, ct);
        }
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation c, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.ContinueAutoScene, SceneBoundaryKind.None,
                c.SceneLocation, c.SceneName,
                fromAssistant ? author == SceneDecisionAuthor.Assistant && t.Contains("入场草稿")
                    ? [new(invited.Id, invited.Name, RoleReferenceEvidence.ExistingRole, [], false)] : []
                    : author == SceneDecisionAuthor.User && t != "嗯"
                        ? [new(invited.Id, invited.Name, RoleReferenceEvidence.ExistingRole, [], false)] : [],
                [], [], [], "当前互动需求", "test"));
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class EntryDirector(Role guest, bool proactive, bool closeAfterReply = false) : ISceneDirectorService
    {
        private SceneTurnPlan Open(Conversation c) => new(SceneRoutingAction.OpenAutoScene, SceneBoundaryKind.ContinuousChange,
            c.SceneLocation, "材料核对", [new(guest.Id, guest.Name, RoleReferenceEvidence.SharedKnowledgeGroup, [], false)],
            [], [], [], "正在核对材料", "proposal");
        private static SceneTurnPlan Stay(Conversation c) => new(SceneRoutingAction.StayPrivate, SceneBoundaryKind.None,
            c.SceneLocation, c.SceneName, [], [], [], [], "", "test");
        public Task<SceneTurnPlan?> ProposePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) =>
            Task.FromResult<SceneTurnPlan?>(proactive ? Open(c) : null);
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(author == SceneDecisionAuthor.Assistant && t.Contains("阿米娅") ? Open(c) : Stay(c));
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation c, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(Stay(c) with { Routing = closeAfterReply && author == SceneDecisionAuthor.Assistant
                ? SceneRoutingAction.CloseAutoScene : SceneRoutingAction.ContinueAutoScene });
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class RuntimeOverride : IDisposable
    {
        private readonly FieldInfo[] fields = new[] { "_signature", "_kernel", "_chatService" }
            .Select(name => typeof(ChatKernelProvider).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!).ToArray();
        private readonly object?[] previous;
        public RuntimeOverride(AiSettings settings, IChatCompletionService model)
        {
            previous = fields.Select(field => field.GetValue(ChatKernelProvider.Shared)).ToArray();
            fields[0].SetValue(ChatKernelProvider.Shared, ChatKernelProvider.BuildSignature(settings));
            fields[1].SetValue(ChatKernelProvider.Shared, new Kernel());
            fields[2].SetValue(ChatKernelProvider.Shared, model);
        }
        public void Dispose()
        {
            for (var index = 0; index < fields.Length; index++)
                fields[index].SetValue(ChatKernelProvider.Shared, previous[index]);
        }
    }

    private sealed class ScriptedChat(string reply, IReadOnlyList<string>? replies = null) : IChatCompletionService
    {
        public List<string> SystemPrompts { get; } = [];
        public List<ChatMessageContent> FinalInstructions { get; } = [];
        public List<string> UserInputs { get; } = [];
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null, CancellationToken cancellationToken = default)
        {
            if (h[0].Content?.StartsWith("你是行为规则核验器", StringComparison.Ordinal) == true)
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant,
                    BehaviorVerdictFixture.Accept(h))]);
            if (h[0].Content?.StartsWith("你是封闭证据蕴含核验器", StringComparison.Ordinal) == true ||
                h[0].Content?.StartsWith("你是单项事实覆盖核验器", StringComparison.Ordinal) == true ||
                h[0].Content?.StartsWith("你是候选全文覆盖核验器", StringComparison.Ordinal) == true)
            {
                using var payload = JsonDocument.Parse(h.Last().Content!);
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant,
                    JsonSerializer.Serialize(new
                    {
                        items = payload.RootElement.GetProperty("items").EnumerateArray().Select(item => BehaviorVerdictFixture.ForItem(item, true, "测试候选符合审核要求。")).ToArray()
                    }))]);
            }
            if (h.Any(message => message.Content?.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) == true))
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, SegmentLedgerFixture.NonFacts(h))]);
            if (h.Any(message => message.Role == AuthorRole.System &&
                message.Content?.Contains("[回复质量审查]", StringComparison.Ordinal) == true))
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, "{\"valid\":true,\"violations\":[],\"facts\":[]}")]);
            throw new InvalidOperationException("This scenario must not make any other utility model request.");
        }
        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Assert.Equal(AuthorRole.User, h.Last().Role);
            var instructions = Assert.Single(h, message => message.Role == AuthorRole.System);
            Assert.Same(h[0], instructions);
            FinalInstructions.Add(instructions);
            UserInputs.Add(string.Join("\n", h.Where(message => message.Role == AuthorRole.User)
                .Select(message => message.Content)));
            SystemPrompts.Add(string.Join("\n", h.Where(message => message.Role == AuthorRole.System)
                .Select(message => message.Content)));
            await Task.Yield();
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, replies?[SystemPrompts.Count - 1] ?? reply);
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required string Root { get; init; }
        public required DbFactory Factory { get; init; }
        public required RoleService Roles { get; init; }
        public required ChatHistoryService History { get; init; }
        public required KnowledgeService Knowledge { get; init; }
        public required SceneLifecycleService Lifecycle { get; init; }
        public required StoryRuntimeService Runtime { get; init; }
        public required FixedConfig Config { get; init; }
        public required Role Main { get; init; }
        public required Role Guest { get; init; }
        public required Conversation Parent { get; init; }
        public required Conversation Scene { get; init; }

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "chatapp-group-events-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "test.db");
            var factory = new DbFactory(path);
            await using (var db = await factory.CreateDbContextAsync()) await db.Database.EnsureCreatedAsync();
            var config = new FixedConfig();
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance, vectors);
            var guest = await roles.CreateAsync(new Role { Name = "阿米娅" });
            var main = await roles.CreateAsync(new Role { Name = "凯尔希" });
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(main.Id);
            var lifecycle = new SceneLifecycleService(factory, vectors);
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(parent.Id, main.Id,
                [(guest.Id, SceneParticipantSource.UserIntroduced)], 0, "会议室", SceneName: "预算会议"));
            var knowledge = new KnowledgeService(factory,
                new ZeroEmbedding(),
                vectors, NullLogger<KnowledgeService>.Instance);
            return new Fixture { Root = root, Factory = factory, Roles = roles, Main = main, Guest = guest,
                History = history, Parent = parent, Scene = scene, Lifecycle = lifecycle, Knowledge = knowledge,
                Runtime = new StoryRuntimeService(factory), Config = config };
        }

        public GroupChatOrchestrator CreateGroup(ISceneDirectorService director, IChatCompletionService chat,
            IMemoryService? memory = null) =>
            new(Config, History, Roles, memory ?? new NoMemory(), Knowledge, director, Lifecycle,
                NullLogger<GroupChatOrchestrator>.Instance, _ => (new Kernel(), chat), Runtime);

        public SceneDirectorService CreateRealDirector(IChatCompletionService chat) =>
            new(Config, History, Roles, Knowledge, NullLogger<SceneDirectorService>.Instance,
                _ => (new Kernel(), chat));

        public ValueTask DisposeAsync()
        {
            Directory.Delete(Root, true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class DbFactory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
    }
    private sealed class FixedConfig : IConfigurationService
    {
        public bool EnableKnowledge { get; set; }
        public bool EnableMemory { get; set; }
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AiSettings
        {
            ApiKey = "test-placeholder", ChatModel = "test-model", EnableKnowledgeBase = EnableKnowledge,
            EnableLongTermMemory = EnableMemory,
            GroupChat = new GroupChatSettings { Mode = GroupChatMode.RoundRobin, MaxSpeakersPerTurn = 2 }
        });
        public Task SaveAsync(AiSettings s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }
    private sealed class NoMemory(Action? onRemember = null) : IMemoryService
    {
        public Task<MemoryReplyContext> PrepareForReplyAsync(int c, int r, string q, CancellationToken ct = default) =>
            Task.FromResult(new MemoryReplyContext([], ""));
        public Task RememberAsync(int r, int? c, string v, CancellationToken ct = default)
        {
            onRemember?.Invoke();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        public Task ProcessConversationAsync(int c, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VectorSearchHit>>([]);
        public Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryEntry>>([]);
        public Task UpdateAsync(int i, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ForgetAsync(int i, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
