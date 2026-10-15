using ChatApp.Core.Models;
using ChatApp.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ChatApp.Tests;

public sealed partial class SceneEntryOrderingTests
{
    [Theory]
    [InlineData("private")]
    [InlineData("private-time")]
    [InlineData("regenerate")]
    [InlineData("greeting")]
    public async Task PrivateReplyIsPersistedBeforeProgressAndStopKeepsCompletedTurn(string path)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        if (path == "regenerate")
        {
            var previousTurn = await fixture.Runtime.StartTurnAsync(fixture.Parent.Id);
            await fixture.History.AddMessageAsync(new Message
            {
                ConversationId = fixture.Parent.Id, RoleId = fixture.Main.Id,
                Author = MessageAuthor.Assistant, Content = "先前的回复。", DialogueTurnId = previousTurn.Id
            });
            await fixture.Runtime.CompleteTurnAsync(previousTurn.Id);
        }
        using var cts = new CancellationTokenSource();
        var replyText = path == "private-time"
            ? "（时间来到下午，她重新理清思路。）\n“我会先说明已经掌握的信息。”"
            : InitialQualityDraft;
        var model = new QualityRetryChat(["accept"], [replyText]);
        using var runtime = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime).BuildServiceProvider();
        var chat = CreateQualityRetryPrivateChat(fixture, services);
        var visible = new List<string>();
        var progress = new InlineProgress<string>(reply =>
        {
            using var db = fixture.Factory.CreateDbContext();
            var saved = Assert.Single(db.Messages, message => message.ConversationId == fixture.Parent.Id &&
                message.Author == MessageAuthor.Assistant);
            Assert.Equal(reply, saved.Content);
            if (path == "private-time") Assert.Equal(NarrativePeriod.PM, saved.NarrativePeriod);
            visible.Add(reply);
            cts.Cancel();
        });
        var confirmations = 0;
        Task<bool> ConfirmTimeAsync(NarrativeTimeAdvanceProposal _, CancellationToken token)
        {
            Assert.False(token.IsCancellationRequested);
            Assert.Empty(visible);
            using var db = fixture.Factory.CreateDbContext();
            Assert.DoesNotContain(db.Messages, message => message.ConversationId == fixture.Parent.Id &&
                message.Author == MessageAuthor.Assistant);
            confirmations++;
            return Task.FromResult(true);
        }

        var result = path switch
        {
            "regenerate" => await chat.RegenerateAsync(fixture.Parent.Id, progress, cts.Token),
            "greeting" => await chat.GreetAsync(fixture.Parent.Id, progress, cts.Token),
            _ => await chat.SendAsync(fixture.Parent.Id, "请说明目前能够确认的内容。", progress, cts.Token,
                confirmTimeAdvanceAsync: path == "private-time" ? ConfirmTimeAsync : null)
        };

        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(result.Content, Assert.Single(visible));
        Assert.Equal(result.Id, Assert.Single(await fixture.History.GetMessagesAsync(fixture.Parent.Id),
            message => message.Author == MessageAuthor.Assistant).Id);
        Assert.Single(model.GenerationRequests);
        Assert.Equal(path == "private-time" ? 1 : 0, confirmations);
        if (path == "private-time")
        {
            Assert.Equal(NarrativePeriod.PM, result.NarrativePeriod);
            Assert.Equal(NarrativePeriod.PM, (await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).Period);
        }
        if (path != "greeting")
        {
            await using var db = fixture.Factory.CreateDbContext();
            Assert.Equal(DialogueTurnStatus.Completed, (await db.DialogueTurns.SingleAsync()).Status);
        }
    }

    [Fact]
    public async Task PrivateTimeConfirmationCancellationPublishesAndSavesNothing()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        using var cts = new CancellationTokenSource();
        var model = new QualityRetryChat(["accept"], ["（时间来到下午，她重新理清思路。）\n“我会先说明已经掌握的信息。”"]);
        using var runtime = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime).BuildServiceProvider();
        var chat = CreateQualityRetryPrivateChat(fixture, services);
        var visible = new List<string>();
        var confirmations = 0;
        var original = await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.SendAsync(fixture.Parent.Id,
            "请说明目前能够确认的内容。", new InlineProgress<string>(visible.Add), cts.Token,
            confirmTimeAdvanceAsync: async (_, _) =>
            {
                confirmations++;
                Assert.Empty(visible);
                Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Parent.Id),
                    message => message.Author == MessageAuthor.Assistant);
                cts.Cancel();
                return true;
            }));

        Assert.Equal(1, confirmations);
        Assert.Empty(visible);
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Parent.Id),
            message => message.Author == MessageAuthor.Assistant);
        Assert.Equal(original.Period, (await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).Period);
    }
}
