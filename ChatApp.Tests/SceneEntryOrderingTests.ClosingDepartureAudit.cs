using System.Reflection;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;

namespace ChatApp.Tests;

public sealed partial class SceneEntryOrderingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ClosingDepartureRecordsOnlyApprovedGuestAtCommittedTimeAndMigratesAllMessages(
        bool userObservedDeparture, bool cancelAfterCommitBoundary)
    {
        await using var fixture = await Fixture.CreateAsync();
        var earlierGuest = await fixture.Roles.CreateAsync(new Role { Name = "能天使" });
        await fixture.Lifecycle.AddParticipantAsync(fixture.Scene.Id, earlierGuest.Id, SceneParticipantSource.UserIntroduced);
        const string earlierText = "（能天使走出会议室。）\n“我先离开。”";
        var earlierMessage = await fixture.History.AddMessageAsync(new Message
        {
            ConversationId = fixture.Scene.Id, RoleId = earlierGuest.Id, Author = MessageAuthor.Assistant,
            SpeakerNameSnapshot = earlierGuest.Name, Content = earlierText, SceneSessionId = fixture.Scene.SceneSessionId
        });
        await fixture.Lifecycle.RemoveParticipantAsync(fixture.Scene.Id, earlierGuest.Id);
        SceneSessionParticipant earlierDeparture;
        await using (var before = fixture.Factory.CreateDbContext())
            earlierDeparture = await before.SceneSessionParticipants.AsNoTracking().SingleAsync(p => p.RoleId == earlierGuest.Id);

        using var cts = new CancellationTokenSource();
        var director = new AuditClosureDirector(fixture.Guest, userObservedDeparture, true,
            userObservedDeparture && cancelAfterCommitBoundary ? cts.Cancel : null);
        const string finalReply = "（时间来到下午，阿米娅站起身，走出会议室。）\n“我的答复已经完成，先告辞了。”";
        var chat = new ScriptedChat(finalReply);
        var history = DispatchProxy.Create<IChatHistoryService, CancelAfterSavedAssistantHistory>();
        var proxy = (CancelAfterSavedAssistantHistory)history;
        proxy.Inner = fixture.History;
        proxy.AfterAssistantSaved = !userObservedDeparture && cancelAfterCommitBoundary ? cts.Cancel : null;
        var group = new GroupChatOrchestrator(fixture.Config, history, fixture.Roles, new NoMemory(),
            fixture.Knowledge, director, fixture.Lifecycle, NullLogger<GroupChatOrchestrator>.Instance,
            _ => (new Kernel(), chat), fixture.Runtime);
        var timeConfirmations = 0;
        var result = await group.SendAsync(fixture.Scene.Id,
            userObservedDeparture ? "（时间来到下午，阿米娅走出会议室。）" : "阿米娅，请说完自己的答复。",
            ct: cts.Token, mentionedRoleIds: [fixture.Guest.Id],
            confirmSceneOpenAsync: (_, _) => throw new InvalidOperationException("Closing must not request scene confirmation."),
            confirmTimeAdvanceAsync: (_, _) => { timeConfirmations++; return Task.FromResult(true); });

        Assert.Equal(cancelAfterCommitBoundary, cts.IsCancellationRequested);
        Assert.Equal(1, timeConfirmations);
        Assert.True(result.SceneClosed);
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Equal(userObservedDeparture ? 0 : 1, chat.SystemPrompts.Count);
        Assert.Equal(userObservedDeparture ? 0 : 1, director.AssistantCalls);
        var clock = await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id);
        Assert.Equal(NarrativePeriod.PM, clock.Period);
        Assert.Null(clock.ActiveSceneConversationId);
        Assert.Null(await fixture.History.GetConversationAsync(fixture.Scene.Id));

        await using var db = fixture.Factory.CreateDbContext();
        var session = await db.SceneSessions.SingleAsync();
        Assert.Equal(SceneSessionStatus.Closed, session.Status);
        Assert.Null(session.TransientConversationId);
        Assert.Equal(NarrativePeriod.PM, session.EndPeriod);
        Assert.Equal(DialogueTurnStatus.Completed, (await db.DialogueTurns.SingleAsync()).Status);
        var guest = await db.SceneSessionParticipants.SingleAsync(p => p.RoleId == fixture.Guest.Id);
        Assert.NotNull(guest.LeftAt);
        Assert.Equal(clock.DayIndex, guest.LeftDayIndex);
        Assert.Equal(clock.Period, guest.LeftPeriod);
        Assert.Equal(clock.MinuteOfDay, guest.LeftMinuteOfDay);
        var main = await db.SceneSessionParticipants.SingleAsync(p => p.RoleId == fixture.Main.Id);
        Assert.Null(main.LeftAt);
        var earlier = await db.SceneSessionParticipants.SingleAsync(p => p.RoleId == earlierGuest.Id);
        Assert.Equal(earlierDeparture.LeftAt, earlier.LeftAt);
        Assert.Equal(earlierDeparture.LeftDayIndex, earlier.LeftDayIndex);
        Assert.Equal(earlierDeparture.LeftPeriod, earlier.LeftPeriod);
        Assert.Equal(earlierDeparture.LeftMinuteOfDay, earlier.LeftMinuteOfDay);

        var messages = await db.Messages.OrderBy(m => m.Id).ToListAsync();
        Assert.All(messages, message => Assert.Equal(fixture.Parent.Id, message.ConversationId));
        Assert.Equal(earlierText, Assert.Single(messages, m => m.Id == earlierMessage.Id).Content);
        Assert.Equal(earlierGuest.Name, Assert.Single(messages, m => m.Id == earlierMessage.Id).SpeakerNameSnapshot);
        var currentUser = Assert.Single(messages, m => m.Author == MessageAuthor.User);
        Assert.Equal(session.Id, currentUser.SceneSessionId);
        if (userObservedDeparture) Assert.Empty(result.Messages);
        else
        {
            var final = Assert.Single(messages, m => m.RoleId == fixture.Guest.Id && m.Author == MessageAuthor.Assistant);
            Assert.Equal(finalReply, final.Content);
            Assert.Equal(fixture.Guest.Name, final.SpeakerNameSnapshot);
            Assert.Equal(NarrativePeriod.PM, final.NarrativePeriod);
            Assert.Equal(final.Id, Assert.Single(result.Messages).Id);
        }
    }

    [Fact]
    public async Task EndingWholeSceneWithoutExplicitDeparturesDoesNotInventParticipantExitAudits()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("不应生成收尾正文。");
        var director = new AuditClosureDirector(fixture.Guest, true, false);

        var result = await fixture.CreateGroup(director, chat).SendAsync(fixture.Scene.Id, "结束这个临时场景。");

        Assert.True(result.SceneClosed);
        Assert.Empty(result.Messages);
        Assert.Empty(chat.SystemPrompts);
        Assert.Equal(0, director.AssistantCalls);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Equal(SceneSessionStatus.Closed, (await db.SceneSessions.SingleAsync()).Status);
        Assert.All(await db.SceneSessionParticipants.ToListAsync(), participant =>
        {
            Assert.Null(participant.LeftAt);
            Assert.Null(participant.LeftDayIndex);
            Assert.Null(participant.LeftPeriod);
            Assert.Null(participant.LeftMinuteOfDay);
        });
    }

    public class CancelAfterSavedAssistantHistory : DispatchProxy
    {
        public IChatHistoryService Inner { get; set; } = null!;
        public Action? AfterAssistantSaved { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var result = method!.Invoke(Inner, args);
            return method.Name == nameof(IChatHistoryService.AddMessageAsync) &&
                args![0] is Message { Author: MessageAuthor.Assistant }
                ? AfterSavedAsync((Task<Message>)result!) : result;
        }
        private async Task<Message> AfterSavedAsync(Task<Message> pending)
        {
            var message = await pending;
            AfterAssistantSaved?.Invoke();
            return message;
        }
    }

    private sealed class AuditClosureDirector(Role guest, bool userClosure, bool includeLeaving,
        Action? afterUserDecision = null) : ISceneDirectorService
    {
        public int AssistantCalls { get; private set; }
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation c, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var assistant = author == SceneDecisionAuthor.Assistant;
            if (assistant) AssistantCalls++;
            var close = userClosure || assistant;
            if (userClosure && !assistant) afterUserDecision?.Invoke();
            return Task.FromResult(new SceneTurnPlan(
                close ? SceneRoutingAction.CloseAutoScene : SceneRoutingAction.ContinueAutoScene,
                SceneBoundaryKind.None, c.SceneLocation, c.SceneName, [],
                close && includeLeaving ? [guest.Id] : [],
                [new GroundedSceneRole(guest.Id, guest.Name, RoleReferenceEvidence.ExistingRole, [], false)],
                [], "已确认的关闭计划", "test"));
        }
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string text, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string text, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
