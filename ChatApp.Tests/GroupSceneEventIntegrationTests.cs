using System.Runtime.CompilerServices;
using System.Reflection;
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
public sealed class GroupSceneEventIntegrationTests
{
    [Theory]
    [InlineData("这次讨论到此结束，结束临时场景，回到私聊。")]
    [InlineData("结束临时场景，回到私聊。")]
    public async Task RealDirectorCommitsExplicitUserSceneClosureWithoutAnyModelCall(string input)
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("（她整理手边的文件。）");
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);
        var events = new List<GroupChatEvent>();
        var confirmations = 0;

        var result = await group.SendAsync(fixture.Scene.Id, input,
            new InlineProgress<GroupChatEvent>(events.Add), confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });

        Assert.True(result.SceneClosed);
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Empty(result.Messages);
        Assert.Equal(0, chat.NonStreamingCalls);
        Assert.Empty(chat.SystemPrompts);
        Assert.Equal(0, confirmations);
        Assert.Single(events.OfType<TurnFinished>());
        Assert.DoesNotContain(events, item => item is SpeakerStarted or SpeakerDelta or SpeakerFinished);
        Assert.Null(await fixture.History.GetConversationAsync(fixture.Scene.Id));
        Assert.Null((await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).ActiveSceneConversationId);
        var saved = await fixture.History.GetMessagesAsync(fixture.Parent.Id);
        Assert.Contains(saved, message => message.Author == MessageAuthor.User && message.Content == input);
        Assert.DoesNotContain(saved, message => message.Author == MessageAuthor.Assistant);
        await using var db = fixture.Factory.CreateDbContext();
        var session = Assert.Single(await db.SceneSessions.ToListAsync());
        Assert.Equal(SceneSessionStatus.Closed, session.Status);
        Assert.NotNull(session.EndedAt);
        var participants = await db.SceneSessionParticipants.OrderBy(participant => participant.RoleId).ToListAsync();
        Assert.Equal(new[] { fixture.Guest.Id, fixture.Main.Id }, participants.Select(participant => participant.RoleId));
        Assert.All(participants, participant => Assert.Equal(session.Id, participant.SceneSessionId));
        Assert.Equal(DialogueTurnStatus.Completed, Assert.Single(await db.DialogueTurns.ToListAsync()).Status);
    }

    [Fact]
    public async Task TemporarySceneClosureInstructionDoesNotCloseAManualGroup()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "手动群聊测试初始化");
        var manual = await fixture.History.CreateGroupConversationAsync("手动群聊", [fixture.Main.Id, fixture.Guest.Id]);
        var chat = new ScriptedChat("（她整理手边的文件。）");
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);

        var result = await group.SendAsync(manual.Id, "这次讨论到此结束，结束临时场景，回到私聊。");

        Assert.False(result.SceneClosed);
        Assert.Null(result.NavigateToConversationId);
        Assert.Equal(2, result.Messages.Count);
        Assert.NotNull(await fixture.History.GetConversationAsync(manual.Id));
        Assert.Equal(2, (await fixture.History.GetMembersAsync(manual.Id)).Count);
    }

    [Fact]
    public async Task AGuestWhoAlreadyLeftDoesNotSpeakAgainDuringSceneClosure()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("（她收好文件，和博士继续核对。）");
        var group = fixture.CreateGroup(new ScriptedDirector(leavingRoleId: fixture.Guest.Id,
            closingLocation: "办公室"), chat);

        var result = await group.SendAsync(fixture.Scene.Id,
            "会议正式结束，阿米娅离开，博士与凯尔希回到办公室。",
            mentionedRoleIds: [fixture.Main.Id, fixture.Guest.Id]);

        Assert.True(result.SceneClosed);
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Empty(chat.SystemPrompts);
        Assert.Empty(result.Messages);
        Assert.Equal("办公室", (await fixture.History.GetConversationAsync(fixture.Parent.Id))!.SceneLocation);
        var messages = await fixture.History.GetMessagesAsync(fixture.Parent.Id);
        Assert.DoesNotContain(messages, message => message.Author == MessageAuthor.Assistant);
        Assert.Contains(messages, message => message.Author == MessageAuthor.User &&
            message.Content == "会议正式结束，阿米娅离开，博士与凯尔希回到办公室。");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task CompletedAssistantSceneClosureDoesNotWaitForAnotherConfirmation(bool? accept)
    {
        await using var fixture = await Fixture.CreateAsync();
        var confirmations = 0;
        var group = fixture.CreateGroup(new ScriptedDirector(closingLocation: "办公室"),
            new ScriptedChat("（会议正式结束，我收好文件离开了会议室，回到办公室。）[[scene-change]]"));

        var result = await group.SendAsync(fixture.Scene.Id, "继续完成眼前的事务。",
            confirmSceneOpenAsync: accept.HasValue ? (proposal, _) =>
            {
                confirmations++;
                Assert.Contains("结束", proposal.Title);
                Assert.Equal("办公室", proposal.Location);
                return Task.FromResult(accept.Value);
            } : null);

        Assert.Equal(0, confirmations);
        Assert.True(result.SceneClosed);
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Null(await fixture.History.GetConversationAsync(fixture.Scene.Id));
        Assert.Equal("办公室", (await fixture.History.GetConversationAsync(fixture.Parent.Id))!.SceneLocation);
        var clock = await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id);
        Assert.Null(clock.ActiveSceneConversationId);
        Assert.NotNull(await fixture.Roles.GetAsync(fixture.Main.Id));
        Assert.NotNull(await fixture.Roles.GetAsync(fixture.Guest.Id));
        var messages = await fixture.History.GetMessagesAsync(fixture.Parent.Id);
        Assert.Contains(messages, message => message.Content.Contains("会议正式结束"));
        Assert.DoesNotContain(messages, message => message.Content.Contains("[[scene-change"));
    }

    [Theory]
    [InlineData("（她把文件收好，转身推门走了出去。）")]
    [InlineData("“博士，我先走了，回头再聊。”")]
    [InlineData("“我负责的部分到此完成，先走了。”")]
    [InlineData("“我的交接事务到此结束，先走一步。”")]
    [InlineData("（她将青签放回桌面，站起身。）\n\n“我的核对完成了，我先回岗位。你们继续，有需要再叫我。”")]
    [InlineData("（她说完，转身向会议室门口走去，脚步平稳地跨出门外。）")]
    [InlineData("（转身走向门口，拉开门走了出去。）")]
    public async Task KnownSpeakerPronounDepartureClosesBeforeAnotherRoleCanReply(string reply)
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat(reply);
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);
        var events = new List<GroupChatEvent>();

        var result = await group.SendAsync(fixture.Scene.Id, "看向阿米娅。",
            new InlineProgress<GroupChatEvent>(events.Add), mentionedRoleIds: [fixture.Guest.Id]);

        Assert.True(result.SceneClosed);
        Assert.Equal(fixture.Parent.Id, result.NavigateToConversationId);
        Assert.Single(result.Messages);
        Assert.Equal(fixture.Guest.Id, result.Messages[0].RoleId);
        Assert.Single(chat.SystemPrompts);
        Assert.Single(events.OfType<SpeakerFinished>());
        Assert.Null(await fixture.History.GetConversationAsync(fixture.Scene.Id));
        Assert.Contains(await fixture.History.GetMessagesAsync(fixture.Parent.Id), message =>
            message.RoleId == fixture.Guest.Id && message.Content == result.Messages[0].Content);
        Assert.Null((await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).ActiveSceneConversationId);
    }

    [Theory]
    [InlineData("（她收好文件，转身走出了房间。）")]
    [InlineData("（阿米娅起身，向凯尔希和华法琳点头示意，走出会议室。）")]
    [InlineData("（她起身，朝凯尔希与华法琳微微点头，走出会议室。）")]
    [InlineData("（放下文件，转向凯尔希和华法琳）\n\n“我的部分到这里。”\n\n（说完，转身走出会议室）")]
    [InlineData("（放下文件，抬眼看向凯尔希和华法琳）\n\n“我的部分到这里。”\n\n（说完，转身走出会议室）")]
    [InlineData("（将文件放回桌面，转向凯尔希和华法琳）\n\n“我的交接事务到此结束，先走一步。”")]
    [InlineData("（将青签放回桌面，站起身。）\n\n“我的核对完成了，我先回岗位。你们继续，有需要再叫我。”")]
    [InlineData("（阿米娅起身走到桌边，目光落在青签与交接单上，确认编号后抬眸。）\n“青签编号是青签-473，核对无误。”\n（她说完，朝凯尔希和华法琳点点头，转身向会议室门口走去，脚步平稳地跨出门外。）")]
    [InlineData("（从桌边站起身，目光落了一眼桌面上的青签，没有再做额外动作。）\n\n“青签编号是青签-473。我这边负责核对的事项已经完成，先告辞了。”\n\n（转身走向门口，拉开门走了出去。）")]
    [InlineData("（转身走向门口，拉开门走了出去。）")]
    public async Task PartialGuestDepartureUpdatesTheNextSpeakersPresenceAndKeepsTheScene(string reply)
    {
        await using var fixture = await Fixture.CreateAsync();
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        await fixture.Lifecycle.AddParticipantAsync(fixture.Scene.Id, third.Id, SceneParticipantSource.UserIntroduced);
        var chat = new ScriptedChat("", [reply, "（她把自己的笔放回桌上。）"]);
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);
        var confirmations = 0;

        var result = await group.SendAsync(fixture.Scene.Id, "看向阿米娅，再看向华法琳。",
            mentionedRoleIds: [fixture.Guest.Id, third.Id], confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });

        Assert.False(result.SceneClosed);
        Assert.Equal(0, confirmations);
        Assert.Equal(new[] { fixture.Guest.Id, third.Id }, result.Messages.Select(message => message.RoleId));
        Assert.Equal(new[] { fixture.Main.Id, third.Id },
            (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Select(member => member.RoleId).Order());
        Assert.DoesNotContain("当前在场角色：阿米娅", chat.SystemPrompts[1]);
        using var nextInput = System.Text.Json.JsonDocument.Parse(chat.UserInputs[1]);
        Assert.DoesNotContain("阿米娅", nextInput.RootElement.GetProperty("Participants").GetRawText());
        Assert.DoesNotContain("阿米娅", nextInput.RootElement.GetProperty("ConfirmedNarrativeState").GetRawText());
        using var nextReview = System.Text.Json.JsonDocument.Parse(chat.ReviewInputs[1]);
        var utterance = Assert.Single(nextReview.RootElement.GetProperty("ConversationUtterances").EnumerateArray());
        Assert.Equal(result.Messages[0].Id, utterance.GetProperty("MessageId").GetInt32());
        Assert.Equal(fixture.Guest.Id, utterance.GetProperty("SpeakerRoleId").GetInt32());
        Assert.Equal("阿米娅", utterance.GetProperty("SpeakerName").GetString());
        Assert.Equal(result.Messages[0].Content, utterance.GetProperty("Content").GetString());
        Assert.DoesNotContain(result.Presentation!.Participants, participant => participant.RoleId == fixture.Guest.Id);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.NotNull((await db.SceneSessionParticipants.SingleAsync(participant =>
            participant.SceneSessionId == fixture.Scene.SceneSessionId && participant.RoleId == fixture.Guest.Id)).LeftAt);
    }

    [Fact]
    public async Task AUserNarratedReturnKeepsTheGuestInTheSceneAndAvailableToReply()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("（她把自己的笔放回桌上。）");
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);

        var result = await group.SendAsync(fixture.Scene.Id,
            "（阿米娅走出会议室，随即又回到桌旁坐下。）继续刚才的分工，暂时不核对编号。");

        Assert.False(result.SceneClosed);
        Assert.Contains(result.Messages, message => message.RoleId == fixture.Guest.Id);
        Assert.Equal(2, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Count);
        Assert.Contains(result.Presentation!.Participants, participant => participant.RoleId == fixture.Guest.Id);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Null((await db.SceneSessionParticipants.SingleAsync(participant =>
            participant.SceneSessionId == fixture.Scene.SceneSessionId && participant.RoleId == fixture.Guest.Id)).LeftAt);
    }

    [Theory]
    [InlineData("（她收好文件，转身走出了房间。）")]
    [InlineData("（她站起身。）\n\n“我先回岗位。你们继续，有需要再叫我。”")]
    [InlineData("（她转身向会议室门口走去，脚步平稳地跨出门外。）")]
    [InlineData("（从桌边站起身。）\n\n“我这边负责核对的事项已经完成，先告辞了。”\n\n（转身走向门口，拉开门走了出去。）")]
    public async Task DepartureInManualGroupNeverClosesOrRemovesItsMembers(string reply)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "手动群聊测试初始化");
        var manual = await fixture.History.CreateGroupConversationAsync("手动群聊", [fixture.Main.Id, fixture.Guest.Id]);
        var chat = new ScriptedChat(reply);
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);

        var result = await group.SendAsync(manual.Id, "继续当前对话。");

        Assert.False(result.SceneClosed);
        Assert.Equal(2, result.Messages.Count);
        Assert.Equal(2, (await fixture.History.GetMembersAsync(manual.Id)).Count);
        Assert.NotNull(await fixture.History.GetConversationAsync(manual.Id));
    }

    [Theory]
    [InlineData(false, 1, 3)]
    [InlineData(true, 1, 3)]
    [InlineData(false, 3, 1)]
    [InlineData(true, 3, 1)]
    public async Task AutoSceneSpeaksOnlyToItsExplicitTargets(bool directorTargets, int targetCount, int configuredCount)
    {
        await using var fixture = await Fixture.CreateAsync();
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        await fixture.Lifecycle.AddParticipantAsync(fixture.Scene.Id, third.Id, SceneParticipantSource.UserIntroduced);
        fixture.Config.GroupChat.MaxSpeakersPerTurn = configuredCount;
        var targets = new[] { fixture.Guest, third, fixture.Main }.Take(targetCount).ToArray();
        var director = new AddressedDirector(directorTargets ? targets : []);
        var chat = new ScriptedChat("（她把自己的笔放回桌上。）", speakerNames: "凯尔希、阿米娅、华法琳");
        var events = new List<GroupChatEvent>();

        var result = await fixture.CreateGroup(director, chat).SendAsync(fixture.Scene.Id,
            "请说明你们各自的部分。", new InlineProgress<GroupChatEvent>(events.Add),
            mentionedRoleIds: directorTargets ? null : targets.Select(role => role.Id).Append(targets[0].Id).Append(999).ToArray());

        Assert.Equal(targets.Select(role => role.Id), result.Messages.Select(message => message.RoleId));
        Assert.Equal(targetCount, chat.SystemPrompts.Count);
        Assert.Equal(targetCount, events.OfType<SpeakerFinished>().Count());
        Assert.Equal(0, chat.SpeakerDirectorCalls);
        Assert.Equal(targetCount, (await fixture.History.GetMessagesAsync(fixture.Scene.Id))
            .Count(message => message.Author == MessageAuthor.Assistant));
        Assert.Equal(3, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Count);
        Assert.False(result.SceneClosed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutoSceneUsesValidUiMentionsBeforeDirectorInferredTargets(bool validUiMention)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Config.GroupChat.MaxSpeakersPerTurn = 3;
        var director = new AddressedDirector([fixture.Main]);
        var chat = new ScriptedChat("（她点了点头。）");

        var result = await fixture.CreateGroup(director, chat).SendAsync(fixture.Scene.Id,
            "请继续讨论分工。", mentionedRoleIds: validUiMention ? [fixture.Guest.Id, 999] : [999]);

        Assert.Equal(validUiMention ? fixture.Guest.Id : fixture.Main.Id, Assert.Single(result.Messages).RoleId);
        Assert.Single(chat.SystemPrompts);
        Assert.Equal(0, chat.SpeakerDirectorCalls);
        Assert.Equal(2, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Count);
    }

    [Theory]
    [InlineData("华法琳、阿米娅、凯尔希", 2, 2)]
    [InlineData("华法琳", 3, 1)]
    public async Task AutoSceneWithoutExplicitTargetsUsesConfiguredCountAsAnUpperBound(
        string selectedNames, int configuredCount, int expectedCount)
    {
        await using var fixture = await Fixture.CreateAsync();
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        await fixture.Lifecycle.AddParticipantAsync(fixture.Scene.Id, third.Id, SceneParticipantSource.UserIntroduced);
        fixture.Config.GroupChat.MaxSpeakersPerTurn = configuredCount;
        var chat = new ScriptedChat("（她把自己的笔放回桌上。）", speakerNames: selectedNames);

        var result = await fixture.CreateGroup(new AddressedDirector([]), chat)
            .SendAsync(fixture.Scene.Id, "请继续当前的话题。");

        Assert.Equal(new[] { third.Id, fixture.Guest.Id }.Take(expectedCount),
            result.Messages.Select(message => message.RoleId));
        Assert.Equal(1, chat.SpeakerDirectorCalls);
        Assert.Contains($"最多 {configuredCount} 个角色", chat.SpeakerDirectorInput);
        Assert.Equal(expectedCount, chat.SystemPrompts.Count);
        Assert.False(result.SceneClosed);
    }

    [Fact]
    public async Task ExplicitMentionInManualHybridStillFillsTheConfiguredSpeakerCount()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "手动选角测试初始化");
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var manual = await fixture.History.CreateGroupConversationAsync("手动群聊",
            [fixture.Main.Id, fixture.Guest.Id, third.Id]);
        fixture.Config.GroupChat.Mode = GroupChatMode.Hybrid;
        fixture.Config.GroupChat.MaxSpeakersPerTurn = 2;
        var chat = new ScriptedChat("（她把自己的笔放回桌上。）", speakerNames: "阿米娅");

        var result = await fixture.CreateGroup(new AddressedDirector([]), chat)
            .SendAsync(manual.Id, "请继续当前的话题。", mentionedRoleIds: [fixture.Guest.Id]);

        Assert.Equal(new[] { fixture.Guest.Id, fixture.Main.Id }, result.Messages.Select(message => message.RoleId));
        Assert.Equal(1, chat.SpeakerDirectorCalls);
        Assert.Contains("必须给足人数", chat.SpeakerDirectorInput);
        Assert.Equal(2, chat.SystemPrompts.Count);
        Assert.Equal(3, (await fixture.History.GetMembersAsync(manual.Id)).Count);
        Assert.False(result.SceneClosed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingParticipantReplyIsSavedWithoutAFalseEntryOrRegeneration(bool declineInitialEntry)
    {
        await using var fixture = await Fixture.CreateAsync();
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var knowledgeGroup = await fixture.Knowledge.CreateGroupAsync("参与者资料");
        await fixture.Roles.SetKnowledgeGroupIdsAsync(fixture.Main.Id, [knowledgeGroup.Id]);
        await fixture.Roles.SetKnowledgeGroupIdsAsync(third.Id, [knowledgeGroup.Id]);
        const string reply = "（凯尔希点了点头，视线落在桌面的青签和交接单上。）\n\n" +
            "“好，那当前分工就是：青签由阿米娅本人核对，交接单待本人核对，棕卡这项目前还缺华法琳本人到场。”";
        var chat = new ScriptedChat(reply);
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);
        var confirmations = 0;
        var events = new List<GroupChatEvent>();

        var result = await group.SendAsync(fixture.Scene.Id,
            declineInitialEntry ? "华法琳走进会议室。凯尔希，请说明当前分工。" : "凯尔希，请说明当前分工。",
            new InlineProgress<GroupChatEvent>(events.Add), mentionedRoleIds: [fixture.Main.Id],
            confirmSceneOpenAsync: async (proposal, _) =>
            {
                confirmations++;
                Assert.Contains(third.Name, proposal.EnteringRoleNames);
                Assert.Empty(events.OfType<SpeakerDelta>());
                Assert.DoesNotContain(await fixture.History.GetMembersAsync(fixture.Scene.Id), member => member.RoleId == third.Id);
                return false;
            });

        Assert.Equal(declineInitialEntry ? 1 : 0, confirmations);
        Assert.Equal(reply, Assert.Single(result.Messages).Content);
        Assert.Single(chat.SystemPrompts);
        Assert.Equal(reply, Assert.Single(await fixture.History.GetMessagesAsync(fixture.Scene.Id),
            message => message.Author == MessageAuthor.Assistant).Content);
        Assert.DoesNotContain(await fixture.History.GetMembersAsync(fixture.Scene.Id), member => member.RoleId == third.Id);
        Assert.False(result.SceneClosed);
    }

    [Fact]
    public async Task ActualParticipantArrivalStillWaitsForConfirmationBeforeAdmissionOrReply()
    {
        await using var fixture = await Fixture.CreateAsync();
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var chat = new ScriptedChat("（她看向你，点了点头。）");
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);
        var confirmations = 0;
        var events = new List<GroupChatEvent>();

        var result = await group.SendAsync(fixture.Scene.Id, "华法琳走进会议室。凯尔希，请继续。",
            new InlineProgress<GroupChatEvent>(events.Add), mentionedRoleIds: [fixture.Main.Id],
            confirmSceneOpenAsync: async (proposal, _) =>
            {
                confirmations++;
                Assert.Contains(third.Name, proposal.EnteringRoleNames);
                Assert.Empty(events.OfType<SpeakerStarted>());
                Assert.Empty(events.OfType<SpeakerDelta>());
                Assert.Empty(chat.SystemPrompts);
                Assert.DoesNotContain(await fixture.History.GetMembersAsync(fixture.Scene.Id), member => member.RoleId == third.Id);
                return true;
            });

        Assert.Equal(1, confirmations);
        Assert.Single(result.Messages);
        Assert.Contains(await fixture.History.GetMembersAsync(fixture.Scene.Id), member => member.RoleId == third.Id);
        Assert.False(result.SceneClosed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task AssistantEntryIsConfirmedBeforeAnyDraftIsPublishedAndRegeneratedForEachSpeaker(bool? accept)
    {
        await using var fixture = await Fixture.CreateAsync();
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var chat = new ScriptedChat("", [
            "（她轻轻拉开门。）\n“入场草稿。”[[scene-change]]",
            "（她把手放回桌边。）\n“第一位正式回复。”",
            "（她把自己的笔放下。）\n“第二位正式回复。”",
            "（她把自己的文件夹合上。）\n“第三位正式回复。”"]);
        var group = fixture.CreateGroup(new DraftEntryDirector(fixture.Main.Id, fixture.Guest.Id, third), chat);
        var confirmations = 0;
        var events = new List<GroupChatEvent>();

        var result = await group.SendAsync(fixture.Scene.Id, "继续处理当前事务。",
            new InlineProgress<GroupChatEvent>(events.Add),
            confirmSceneOpenAsync: accept.HasValue ? async (proposal, _) =>
            {
                confirmations++;
                Assert.Contains(third.Name, proposal.EnteringRoleNames);
                Assert.Empty(events.OfType<SpeakerStarted>());
                Assert.Empty(events.OfType<SpeakerDelta>());
                Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id),
                    message => message.Author == MessageAuthor.Assistant);
                Assert.DoesNotContain(await fixture.History.GetMembersAsync(fixture.Scene.Id),
                    member => member.RoleId == third.Id);
                return accept.Value;
            } : null);

        Assert.Equal(accept.HasValue ? 1 : 0, confirmations);
        Assert.Equal(accept == true ? 3 : 2, result.Messages.Count);
        Assert.DoesNotContain(result.Messages, message => message.Content.Contains("草稿"));
        Assert.DoesNotContain(events.OfType<SpeakerDelta>(), item => item.Delta.Contains("草稿"));
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id),
            message => message.Content.Contains("草稿"));
        Assert.Equal(accept == true, (await fixture.History.GetMembersAsync(fixture.Scene.Id))
            .Any(member => member.RoleId == third.Id));
        Assert.Equal(accept == true, result.Messages.Any(message => message.RoleId == third.Id));
        Assert.Equal(result.Messages.Select(message => message.RoleId).Distinct().Count(), result.Messages.Count);
        if (accept == true)
        {
            Assert.All(chat.GenerationContexts.Skip(1), prompt =>
            {
                Assert.Contains(third.Name, prompt);
                Assert.DoesNotContain("场景变化已取消", prompt);
            });
        }
        else
        {
            Assert.All(chat.GenerationContexts.Skip(1), prompt => Assert.Contains("场景变化已取消", prompt));
        }
    }

    [Fact]
    public async Task RepeatedUnconfirmedEntryDraftsFailClosedWithoutPublishingOrAdmittingAnyone()
    {
        await using var fixture = await Fixture.CreateAsync();
        var third = await fixture.Roles.CreateAsync(new Role { Name = "华法琳" });
        var chat = new ScriptedChat("（她轻轻拉开门。）\n“入场草稿。”[[scene-change]]");
        var group = fixture.CreateGroup(new DraftEntryDirector(fixture.Main.Id, fixture.Guest.Id, third), chat);
        var events = new List<GroupChatEvent>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => group.SendAsync(fixture.Scene.Id,
            "继续处理当前事务。", new InlineProgress<GroupChatEvent>(events.Add)));

        Assert.Equal(3, chat.SystemPrompts.Count);
        Assert.Empty(events.OfType<SpeakerDelta>());
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id),
            message => message.Author == MessageAuthor.Assistant);
        Assert.DoesNotContain(await fixture.History.GetMembersAsync(fixture.Scene.Id),
            member => member.RoleId == third.Id);
    }

    [Fact]
    public async Task DeclinedLocationChangeDoesNotSuppressALaterCompletedGuestDeparture()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("（她收好文件，转身推门走了出去。）");
        var group = fixture.CreateGroup(fixture.CreateRealDirector(chat), chat);
        var confirmations = 0;

        var result = await group.SendAsync(fixture.Scene.Id, "阿米娅，我们来到休息室继续。",
            mentionedRoleIds: [fixture.Guest.Id], confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });

        Assert.Equal(1, confirmations);
        Assert.True(result.SceneClosed);
        Assert.Single(result.Messages);
        Assert.Equal(fixture.Guest.Id, result.Messages[0].RoleId);
        Assert.Equal("会议室", (await fixture.History.GetConversationAsync(fixture.Parent.Id))!.SceneLocation);
    }

    [Fact]
    public async Task RejectingUserTransitionDoesNotReproposeItFromAssistantTextInTheSameTurn()
    {
        await using var fixture = await Fixture.CreateAsync();
        var confirmations = 0;
        var director = new ScriptedDirector(proposeLocation: true);
        var chat = new ScriptedChat("", ["（两人走进休息室，在桌边坐下。）[[scene-change]]",
            "（她整理手边的文件。）", "（她把自己的笔放回桌上。）"]);
        var group = fixture.CreateGroup(director, chat);

        await group.SendAsync(fixture.Scene.Id, "去休息室继续。",
            confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });

        Assert.Equal(1, confirmations);
        Assert.Equal(1, director.AssistantCalls);
        Assert.Equal("会议室", (await fixture.History.GetConversationAsync(fixture.Scene.Id))!.SceneLocation);
        Assert.All(chat.FinalInstructions, message =>
        {
            Assert.Equal(AuthorRole.System, message.Role);
        });
        Assert.All(chat.GenerationContexts, prompt =>
        {
            Assert.Contains("场景变化已取消", prompt);
            Assert.Contains("地点：会议室", prompt);
        });
        Assert.Contains("我取消", chat.UserInputs[0]);
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(fixture.Scene.Id),
            message => message.Author == MessageAuthor.Assistant && message.Content.Contains("休息室"));
    }

    [Fact]
    public async Task SceneNameOnlyUpdateDoesNotAskToCreateOrReplaceTheGroup()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("“资料已经备齐。”");
        var group = fixture.CreateGroup(new ScriptedDirector(renameOnly: true), chat);
        var confirmations = 0;
        var result = await group.SendAsync(fixture.Scene.Id, "继续当前会议。",
            confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(true);
            });

        Assert.Equal(0, confirmations);
        var conversation = (await fixture.History.GetConversationAsync(fixture.Scene.Id))!;
        Assert.Equal("行动会议", conversation.SceneName);
        Assert.Equal("会议室", conversation.SceneLocation);
        Assert.Equal(2, (await fixture.History.GetMembersAsync(fixture.Scene.Id)).Count);
        Assert.Contains("行动会议", Assert.IsType<ConversationPresentationSnapshot>(result.Presentation).Title);
    }

    [Fact]
    public async Task ConfirmedLocationAndTimeReachEverySpeakerInTheSameTurn()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("（她核对眼前的文件，继续记录。）");
        var group = fixture.CreateGroup(new ScriptedDirector(proposeLocation: true), chat);
        var timeConfirmations = 0;

        var result = await group.SendAsync(fixture.Scene.Id, "现在上午10:00，去休息室继续核对。",
            confirmSceneOpenAsync: (_, _) => Task.FromResult(true),
            confirmTimeAdvanceAsync: (_, _) =>
            {
                timeConfirmations++;
                return Task.FromResult(true);
            });

        Assert.Equal(1, timeConfirmations);
        Assert.Equal(2, chat.SystemPrompts.Count);
        Assert.All(chat.SystemPrompts, prompt =>
        {
            Assert.Contains("地点：休息室", prompt);
            Assert.Contains("10:00", prompt);
            Assert.Contains("本轮已确认时间推进", prompt);
            Assert.DoesNotContain("地点：会议室", prompt);
        });
        Assert.Equal(600, (await fixture.Runtime.GetForConversationAsync(fixture.Scene.Id)).MinuteOfDay);
        Assert.Contains("10:00", Assert.IsType<ConversationPresentationSnapshot>(result.Presentation).Title);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectedTimeIsNotProposedAgainByLaterSpeakers(bool userRequestsTime)
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("（现在下午14:30。她继续整理手边文件。）");
        var group = fixture.CreateGroup(new ScriptedDirector(), chat);
        var confirmations = 0;

        var result = await group.SendAsync(fixture.Scene.Id,
            userRequestsTime ? "现在下午14:30，继续整理。" : "继续整理手边文件。",
            confirmTimeAdvanceAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(false);
            });

        Assert.Equal(1, confirmations);
        Assert.Equal(2, chat.SystemPrompts.Count);
        Assert.Contains("本轮时间推进未确认", chat.SystemPrompts[1]);
        if (userRequestsTime) Assert.Contains("本轮时间推进未确认", chat.SystemPrompts[0]);
        Assert.All(result.Messages, message => Assert.Null(message.NarrativeMinuteOfDay));
        Assert.Null((await fixture.Runtime.GetForConversationAsync(fixture.Scene.Id)).MinuteOfDay);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Empty(await db.NarrativeTimelineEvents.ToListAsync());
    }

    [Fact]
    public async Task AssistantTimeCommitUpdatesReturnedMessagesAndTheNextSpeakerPrompt()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new ScriptedChat("（现在下午14:30。她继续整理手边文件。）");
        var group = fixture.CreateGroup(new ScriptedDirector(), chat);
        var confirmations = 0;
        var result = await group.SendAsync(fixture.Scene.Id, "继续整理手边文件。",
            confirmTimeAdvanceAsync: (_, _) =>
            {
                confirmations++;
                return Task.FromResult(true);
            });

        Assert.Equal(1, confirmations);
        Assert.Equal(2, result.Messages.Count);
        Assert.All(result.Messages, message => Assert.Equal(870, message.NarrativeMinuteOfDay));
        Assert.Contains("本轮已确认时间推进", chat.SystemPrompts[1]);
        Assert.Contains("14:30", chat.SystemPrompts[1]);
        Assert.Contains("14:30", Assert.IsType<ConversationPresentationSnapshot>(result.Presentation).Title);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Single(await db.NarrativeTimelineEvents.ToListAsync());
        foreach (var message in result.Messages)
            Assert.Equal(message.NarrativeMinuteOfDay,
                (await db.Messages.SingleAsync(item => item.Id == message.Id)).NarrativeMinuteOfDay);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public async Task PrivateTimeConfirmationIsConsumedOnceAndReturnedSnapshotMatchesPersistence(
        bool userRequestsTime, bool accept, bool rejectScene)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "准备私聊测试", "测试初始化");
        var chat = new ScriptedChat("（现在下午14:30。她继续整理手边文件。）");
        var registrations = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime);
        if (rejectScene)
        {
            var director = new ScriptedDirector(enteringRoleId: fixture.Guest.Id);
            registrations.AddSingleton<ISceneDirectorService>(director)
                .AddSingleton<ISceneLifecycleService>(fixture.Lifecycle)
                .AddSingleton<IGroupChatService>(fixture.CreateGroup(director, chat));
        }
        using var services = registrations.BuildServiceProvider();
        var orchestrator = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);
        var settings = await fixture.Config.LoadAsync();
        var provider = ChatKernelProvider.Shared;
        var fields = new[] { "_signature", "_kernel", "_chatService" }
            .Select(name => typeof(ChatKernelProvider).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!).ToArray();
        var saved = fields.Select(field => field.GetValue(provider)).ToArray();
        try
        {
            fields[0].SetValue(provider, ChatKernelProvider.BuildSignature(settings));
            fields[1].SetValue(provider, new Kernel());
            fields[2].SetValue(provider, chat);
            var confirmations = 0;
            var sceneConfirmations = 0;
            var result = await orchestrator.SendAsync(fixture.Parent.Id,
                (userRequestsTime ? "现在下午14:30，继续整理。" : "继续整理手边文件。") +
                    (rejectScene ? "阿米娅抱着文件推门而入。" : ""),
                confirmSceneOpenAsync: (_, _) =>
                {
                    sceneConfirmations++;
                    return Task.FromResult(false);
                },
                confirmTimeAdvanceAsync: (_, _) =>
                {
                    confirmations++;
                    return Task.FromResult(accept);
                });

            Assert.Equal(1, confirmations);
            if (userRequestsTime)
                Assert.Contains(accept ? "本轮已确认时间推进" : "本轮时间推进未确认", Assert.Single(chat.SystemPrompts));
            if (userRequestsTime && !accept)
            {
                var instruction = Assert.Single(chat.FinalInstructions);
                Assert.Equal(AuthorRole.System, instruction.Role);
                Assert.Contains("时间变化已取消", instruction.Content);
                Assert.Contains("当前在场角色：凯尔希", instruction.Content);
                Assert.Contains("我取消", Assert.Single(chat.UserInputs));
            }
            if (rejectScene)
            {
                Assert.Equal(1, sceneConfirmations);
                Assert.Contains("场景变化已取消", Assert.Single(chat.FinalInstructions).Content);
                Assert.Null((await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).ActiveSceneConversationId);
            }
            Assert.Equal(accept ? 870 : null, result.NarrativeMinuteOfDay);
            await using var db = fixture.Factory.CreateDbContext();
            Assert.DoesNotContain(await db.Messages.ToListAsync(), item =>
                item.Content.Contains("【确认操作】", StringComparison.Ordinal));
            Assert.Equal(result.NarrativeMinuteOfDay,
                (await db.Messages.SingleAsync(item => item.Id == result.Id)).NarrativeMinuteOfDay);
            Assert.Equal(accept ? 1 : 0, await db.NarrativeTimelineEvents.CountAsync());
        }
        finally
        {
            for (var index = 0; index < fields.Length; index++) fields[index].SetValue(provider, saved[index]);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task PrivateQualityGatePublishesOnlyAcceptedRetryAndNeverAppliesRejectedEvents(
        bool locallyInvalid, bool acceptRetry)
    {
        const string acceptedReply = "（凯尔希将手边待核的问题逐项记下，停在日期和编号的位置。）\n" +
            "\"目前能确认的仍是你提出的核对需求，具体的日期、编号与手续结果尚不清楚。我先把已知内容和待核事项分开，" +
            "后续只根据真实提供的资料补全，不把缺少记录当作已经查证的结论。\"";
        var rejectedReply = (locallyInvalid ? "嗯。" :
            "（凯尔希翻开一份新档案。）\n\"现在下午14:30，我已确认档案编号为ZX731，所有登记手续都已完成。我们已经走进资料室。\"") +
            "[[time-advance]][[scene-change]]";
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "准备私聊测试", "测试初始化");
        var originalMessages = await fixture.History.GetMessagesAsync(fixture.Parent.Id);
        var originalMessageIds = originalMessages.Select(message => message.Id).ToHashSet();
        var chat = new QualityScriptedChat(rejectedReply, acceptedReply, locallyInvalid, acceptRetry);
        var director = new ScriptedDirector(enteringRoleId: fixture.Guest.Id);
        using var services = new ServiceCollection()
            .AddSingleton<IStoryRuntimeService>(fixture.Runtime)
            .AddSingleton<ISceneDirectorService>(director)
            .AddSingleton<ISceneLifecycleService>(fixture.Lifecycle)
            .BuildServiceProvider();
        using var runtimeOverride = new RuntimeOverride(await fixture.Config.LoadAsync(), chat);
        var orchestrator = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);
        var progress = new CapturedProgress();
        var sceneConfirmations = 0;
        var timeConfirmations = 0;
        Task<Message> SendAsync() => orchestrator.SendAsync(fixture.Parent.Id, "请说明目前能确认什么。", progress,
            confirmSceneOpenAsync: (_, _) =>
            {
                sceneConfirmations++;
                return Task.FromResult(true);
            },
            confirmTimeAdvanceAsync: (_, _) =>
            {
                timeConfirmations++;
                return Task.FromResult(true);
            });

        if (acceptRetry)
        {
            var reply = await SendAsync();
            Assert.Equal(acceptedReply, reply.Content);
            Assert.Equal(acceptedReply, string.Concat(progress.Values));
            Assert.Null(reply.NavigateToConversationId);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(SendAsync);
            Assert.Empty(progress.Values);
        }

        Assert.Equal(2, chat.StreamCalls);
        Assert.Equal(locallyInvalid ? acceptRetry ? 1 : 0 : 2, chat.ReviewCalls);
        Assert.Equal(0, sceneConfirmations);
        Assert.Equal(0, timeConfirmations);
        var saved = (await fixture.History.GetMessagesAsync(fixture.Parent.Id))
            .Where(message => !originalMessageIds.Contains(message.Id)).ToList();
        Assert.Single(saved, message => message.Author == MessageAuthor.User);
        Assert.Equal(acceptRetry ? 1 : 0, saved.Count(message => message.Author == MessageAuthor.Assistant));
        Assert.DoesNotContain(saved, message => message.Content.Contains("ZX731", StringComparison.Ordinal));
        Assert.DoesNotContain(saved, message => message.Content.Contains("[[", StringComparison.Ordinal));
        if (acceptRetry)
            Assert.Equal(acceptedReply, Assert.Single(saved, message => message.Author == MessageAuthor.Assistant).Content);
        var snapshot = await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id);
        Assert.Null(snapshot.ActiveSceneConversationId);
        Assert.Null(snapshot.MinuteOfDay);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Empty(await db.NarrativeTimelineEvents.ToListAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task FailedInitialSceneReplyKeepsConfirmedSceneAndAcceptedMessagesForContinuation(
        bool acceptFirstSpeaker, bool canceled)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "准备入场测试", "测试初始化");
        var chat = new SceneFailureChat(acceptFirstSpeaker, canceled);
        var director = new OpeningDirector(fixture.Main, fixture.Guest);
        var group = fixture.CreateGroup(director, chat);
        using var services = new ServiceCollection()
            .AddSingleton<IStoryRuntimeService>(fixture.Runtime)
            .AddSingleton<ISceneDirectorService>(director)
            .AddSingleton<ISceneLifecycleService>(fixture.Lifecycle)
            .AddSingleton<IGroupChatService>(group)
            .BuildServiceProvider();
        var orchestrator = new ChatOrchestrator(fixture.Config, fixture.History, fixture.Roles, new NoMemory(),
            fixture.Knowledge, services, NullLogger<ChatOrchestrator>.Instance);
        const string input = "阿米娅走进来，我们继续核对现有材料。";

        var failure = await Assert.ThrowsAsync<SceneReplyFailedException>(() =>
            orchestrator.SendAsync(fixture.Parent.Id, input,
                confirmSceneOpenAsync: (_, _) => Task.FromResult(true)));

        var scene = Assert.IsType<Conversation>(await fixture.Lifecycle.FindActiveForParentAsync(fixture.Parent.Id));
        Assert.Equal(scene.Id, failure.SceneConversationId);
        Assert.Equal(canceled, failure.WasCanceled);
        Assert.Contains(canceled ? "操作已取消" : "回复未通过", failure.Message);
        Assert.Equal(scene.Id, (await fixture.Runtime.GetForConversationAsync(fixture.Parent.Id)).ActiveSceneConversationId);
        Assert.Contains(await fixture.History.GetMessagesAsync(fixture.Parent.Id), message =>
            message.Author == MessageAuthor.User && message.Content == input);
        var accepted = (await fixture.History.GetMessagesAsync(scene.Id))
            .Where(message => message.Author == MessageAuthor.Assistant).ToList();
        Assert.Equal(acceptFirstSpeaker ? 1 : 0, accepted.Count);
        Assert.All(accepted, message => Assert.Equal(SceneFailureChat.AcceptedReply, message.Content));
        Assert.Equal(2, (await fixture.History.GetMembersAsync(scene.Id)).Count);

        var continued = await fixture.CreateGroup(new ScriptedDirector(),
                new ScriptedChat("“我先整理已知内容，尚未确认的日期仍列为待核事项。”"))
            .SendAsync(scene.Id, "请继续整理现有材料。", mentionedRoleIds: [fixture.Main.Id, fixture.Guest.Id]);
        Assert.Equal(2, continued.Messages.Count);
        Assert.False(continued.SceneClosed);
    }

    private sealed class SceneFailureChat(bool acceptFirstSpeaker, bool canceled) : IChatCompletionService
    {
        public const string AcceptedReply = "“我先整理现有材料，具体日期尚未明确，目前不作推测。”";
        private int calls;
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory history,
            PromptExecutionSettings? settings = null, Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            if (history[0].Content?.StartsWith("你是行为规则核验器", StringComparison.Ordinal) == true)
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant,
                    BehaviorVerdictFixture.Accept(history))]);
            if (history[0].Content?.StartsWith("你是封闭证据蕴含核验器", StringComparison.Ordinal) == true ||
                history[0].Content?.StartsWith("你是单项事实覆盖核验器", StringComparison.Ordinal) == true ||
                history[0].Content?.StartsWith("你是候选全文覆盖核验器", StringComparison.Ordinal) == true)
            {
                using var batch = System.Text.Json.JsonDocument.Parse(history.Last().Content!);
                var items = batch.RootElement.GetProperty("items").EnumerateArray()
                    .Select(item => BehaviorVerdictFixture.ForItem(item, true, "fixture supported")).ToArray();
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new ChatMessageContent(AuthorRole.Assistant,
                    System.Text.Json.JsonSerializer.Serialize(new { items }))]);
            }
            if (history.Any(message => message.Content?.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) == true))
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, SegmentLedgerFixture.NonFacts(history))]);
            Assert.Contains(history, message => message.Role == AuthorRole.System &&
                message.Content?.Contains("[回复质量审查]", StringComparison.Ordinal) == true);
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                [new ChatMessageContent(AuthorRole.Assistant, "{\"valid\":true,\"violations\":[],\"facts\":[]}")]);
        }
        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory history,
            PromptExecutionSettings? settings = null, Kernel? kernel = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (calls++ == 0 && acceptFirstSpeaker)
                yield return new StreamingChatMessageContent(AuthorRole.Assistant, AcceptedReply);
            else if (canceled)
                throw new OperationCanceledException();
            else
                yield return new StreamingChatMessageContent(AuthorRole.Assistant, "嗯。");
        }
    }

    private sealed class OpeningDirector(Role main, Role guest) : ISceneDirectorService
    {
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation conversation, Role role, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.OpenAutoScene, SceneBoundaryKind.ContinuousChange,
                "办公室", "资料核对", [Grounded(guest)], [], [Grounded(main), Grounded(guest)], [], "用户明确入场", "test"));
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation conversation, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.ContinueAutoScene, SceneBoundaryKind.None,
                conversation.SceneLocation, conversation.SceneName, [], [], [], [], "继续场景", "test"));
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        private static GroundedSceneRole Grounded(Role role) =>
            new(role.Id, role.Name, RoleReferenceEvidence.UserExplicitExistingRole, [], false);
    }

    private sealed class CapturedProgress : IProgress<string>
    {
        public List<string> Values { get; } = [];
        public void Report(string value) => Values.Add(value);
    }

    private sealed class QualityScriptedChat(string rejectedReply, string acceptedReply,
        bool locallyInvalid, bool acceptRetry) : IChatCompletionService
    {
        private bool latestAccepted;
        public int StreamCalls { get; private set; }
        public int ReviewCalls { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory history,
            PromptExecutionSettings? settings = null, Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            if (history[0].Content?.StartsWith("你是行为规则核验器", StringComparison.Ordinal) == true)
            {
                using var request = System.Text.Json.JsonDocument.Parse(history.Last().Content!);
                var item = request.RootElement.GetProperty("items")[0];
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant,
                    latestAccepted ? BehaviorVerdictFixture.Accept(history) : System.Text.Json.JsonSerializer.Serialize(new {
                        items = new[] { BehaviorVerdictFixture.ForItem(item, false, "测试要求重新提供实质回应") } }))]);
            }
            if (history[0].Content?.StartsWith("你是封闭证据蕴含核验器", StringComparison.Ordinal) == true ||
                history[0].Content?.StartsWith("你是单项事实覆盖核验器", StringComparison.Ordinal) == true ||
                history[0].Content?.StartsWith("你是候选全文覆盖核验器", StringComparison.Ordinal) == true)
            {
                using var batch = System.Text.Json.JsonDocument.Parse(history.Last().Content!);
                var items = batch.RootElement.GetProperty("items").EnumerateArray()
                    .Select(item => BehaviorVerdictFixture.ForItem(item, true, "fixture supported")).ToArray();
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new ChatMessageContent(AuthorRole.Assistant,
                    System.Text.Json.JsonSerializer.Serialize(new { items }))]);
            }
            if (history.Any(message => message.Content?.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) == true))
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, SegmentLedgerFixture.NonFacts(history))]);
            Assert.Contains(history, message => message.Role == AuthorRole.System &&
                message.Content?.Contains("[回复质量审查]", StringComparison.Ordinal) == true);
            ReviewCalls++;
            var accepted = acceptRetry && (locallyInvalid || ReviewCalls > 1);
            latestAccepted = accepted;
            using var initial = System.Text.Json.JsonDocument.Parse(history.Last().Content!);
            var candidate = initial.RootElement.GetProperty("CandidateReply").GetString()!;
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new ChatMessageContent(AuthorRole.Assistant,
                accepted || !candidate.Contains("ZX731") ? "{\"valid\":true,\"violations\":[],\"facts\":[]}" :
                    "{\"valid\":false,\"violations\":[{\"factIndex\":0,\"reason\":\"日期、编号和手续结果没有资料依据\"}],\"facts\":[{\"claim\":\"ZX731\",\"sourceIds\":[]}]}")]);
        }
        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory history,
            PromptExecutionSettings? settings = null, Kernel? kernel = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Assert.Equal(AuthorRole.System, history[0].Role);
            Assert.Single(history, message => message.Role == AuthorRole.System);
            Assert.Equal(AuthorRole.User, history[^1].Role);
            var reply = StreamCalls++ == 0 || !acceptRetry ? rejectedReply : acceptedReply;
            await Task.Yield();
            foreach (var character in reply)
                yield return new StreamingChatMessageContent(AuthorRole.Assistant, character.ToString());
        }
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

    private sealed class ScriptedDirector(bool proposeLocation = false, int? leavingRoleId = null,
        int? enteringRoleId = null, bool renameOnly = false, string? closingLocation = null) : ISceneDirectorService
    {
        public int AssistantCalls { get; private set; }
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation conversation, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default)
        {
            if (author == SceneDecisionAuthor.Assistant) AssistantCalls++;
            return Task.FromResult(new SceneTurnPlan(
                leavingRoleId is null && (proposeLocation || renameOnly || author == SceneDecisionAuthor.User)
                    ? SceneRoutingAction.ContinueAutoScene : SceneRoutingAction.CloseAutoScene,
                proposeLocation || renameOnly ? SceneBoundaryKind.ContinuousChange
                    : author == SceneDecisionAuthor.User ? SceneBoundaryKind.None : SceneBoundaryKind.HardCut,
                proposeLocation ? "休息室" : closingLocation ?? conversation.SceneLocation,
                proposeLocation ? "休息" : renameOnly ? "行动会议" : conversation.SceneName,
                [], leavingRoleId.HasValue ? [leavingRoleId.Value] : [], [], [], "会议实际结束", "test"));
        }
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.OpenAutoScene, SceneBoundaryKind.HardCut,
                c.SceneLocation, c.SceneName,
                [new GroundedSceneRole(enteringRoleId, "阿米娅", RoleReferenceEvidence.ExistingRole, [], false)],
                [], [], [], "实际入场", "test"));
    }

    private sealed class DraftEntryDirector(int mainId, int guestId, Role enteringRole) : ISceneDirectorService
    {
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation conversation, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.ContinueAutoScene, SceneBoundaryKind.None,
                conversation.SceneLocation, conversation.SceneName,
                author == SceneDecisionAuthor.Assistant && text.Contains("入场草稿")
                    ? [new GroundedSceneRole(enteringRole.Id, enteringRole.Name, RoleReferenceEvidence.ExistingRole, [], false)]
                    : [],
                [],
                [new GroundedSceneRole(mainId, "凯尔希", RoleReferenceEvidence.ExistingRole, [], false),
                    new GroundedSceneRole(guestId, "阿米娅", RoleReferenceEvidence.ExistingRole, [], false)],
                [], "已验证的候选入场", "test"));
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class AddressedDirector(IReadOnlyList<Role> targets) : ISceneDirectorService
    {
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation conversation, string text,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) =>
            Task.FromResult(new SceneTurnPlan(SceneRoutingAction.ContinueAutoScene, SceneBoundaryKind.None,
                conversation.SceneLocation, conversation.SceneName, [], [],
                targets.Select(role => new GroundedSceneRole(role.Id, role.Name,
                    RoleReferenceEvidence.ExistingRole, [], false)).ToArray(), [], "本轮受话角色", "test"));
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class ScriptedChat(string reply, IReadOnlyList<string>? replies = null,
        string? speakerNames = null) : IChatCompletionService
    {
        public int NonStreamingCalls { get; private set; }
        public int SpeakerDirectorCalls { get; private set; }
        public string? SpeakerDirectorInput { get; private set; }
        public List<string> SystemPrompts { get; } = [];
        public List<string> GenerationContexts { get; } = [];
        public List<ChatMessageContent> FinalInstructions { get; } = [];
        public List<string> UserInputs { get; } = [];
        public List<string> ReviewInputs { get; } = [];
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null, CancellationToken cancellationToken = default)
        {
            NonStreamingCalls++;
            if (h.Any(message => message.Role == AuthorRole.System &&
                message.Content?.StartsWith("你是群聊调度员", StringComparison.Ordinal) == true))
            {
                SpeakerDirectorCalls++;
                SpeakerDirectorInput = h.Last().Content;
                if (speakerNames is not null)
                    return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                        [new ChatMessageContent(AuthorRole.Assistant, speakerNames)]);
            }
            if (h[0].Content?.StartsWith("你是行为规则核验器", StringComparison.Ordinal) == true)
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant,
                    BehaviorVerdictFixture.Accept(h))]);
            if (h[0].Content?.StartsWith("你是封闭证据蕴含核验器", StringComparison.Ordinal) == true ||
                h[0].Content?.StartsWith("你是单项事实覆盖核验器", StringComparison.Ordinal) == true ||
                h[0].Content?.StartsWith("你是候选全文覆盖核验器", StringComparison.Ordinal) == true)
            {
                using var batch = System.Text.Json.JsonDocument.Parse(h.Last().Content!);
                var items = batch.RootElement.GetProperty("items").EnumerateArray()
                    .Select(item => BehaviorVerdictFixture.ForItem(item, true, "fixture supported")).ToArray();
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new ChatMessageContent(AuthorRole.Assistant,
                    System.Text.Json.JsonSerializer.Serialize(new { items }))]);
            }
            if (h.Any(message => message.Content?.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) == true))
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, SegmentLedgerFixture.NonFacts(h))]);
            if (h.Any(message => message.Role == AuthorRole.System &&
                message.Content?.Contains("[回复质量审查]", StringComparison.Ordinal) == true))
            {
                ReviewInputs.Add(h.Last().Content!);
                return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                    [new ChatMessageContent(AuthorRole.Assistant, "{\"valid\":true,\"violations\":[],\"facts\":[]}")]);
            }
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
            GenerationContexts.Add(string.Join("\n", h.Select(message => message.Content)));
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
                new OpenAIEmbeddingService(config, NullLogger<OpenAIEmbeddingService>.Instance),
                vectors, NullLogger<KnowledgeService>.Instance);
            return new Fixture { Root = root, Factory = factory, Roles = roles, Main = main, Guest = guest,
                History = history, Parent = parent, Scene = scene, Lifecycle = lifecycle, Knowledge = knowledge,
                Runtime = new StoryRuntimeService(factory), Config = config };
        }

        public GroupChatOrchestrator CreateGroup(ISceneDirectorService director, IChatCompletionService chat) =>
            new(Config, History, Roles, new NoMemory(), Knowledge, director, Lifecycle,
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
        public GroupChatSettings GroupChat { get; } = new() { Mode = GroupChatMode.RoundRobin, MaxSpeakersPerTurn = 2 };
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AiSettings
        {
            ApiKey = "test-placeholder", ChatModel = "test-model",
            GroupChat = GroupChat
        });
        public Task SaveAsync(AiSettings s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }
    private sealed class NoMemory : IMemoryService
    {
        public Task<MemoryReplyContext> PrepareForReplyAsync(int c, int r, string q, CancellationToken ct = default) =>
            Task.FromResult(new MemoryReplyContext([], ""));
        public Task RememberAsync(int r, int? c, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ProcessConversationAsync(int c, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VectorSearchHit>>([]);
        public Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryEntry>>([]);
        public Task UpdateAsync(int i, string v, CancellationToken ct = default) => Task.CompletedTask;
        public Task ForgetAsync(int i, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
