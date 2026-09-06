using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using ChatApp.Core.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public sealed class SceneLifecycleTests
{
    [Fact]
    public async Task AutoSceneInheritsPrivateHistoryWithoutCopyAndClosesBackTransactionally()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Name = "凯尔希", Avatar = "K" }, new Role { Name = "阿米娅", Avatar = "A" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var lifecycle = new SceneLifecycleService(factory);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var oldMessage = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id, RoleId = 1, Author = MessageAuthor.Assistant, Content = "先批文件"
            });
            var trigger = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id, RoleId = 1, Author = MessageAuthor.User, Content = "（阿米娅走进会议室）"
            });

            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(parent.Id, 1,
                [(2, SceneParticipantSource.UserIntroduced)], trigger.Id, "会议室", "08-23 14:00"));

            Assert.Equal(ConversationOrigin.AutoScene, scene.Origin);
            Assert.Equal("会议室交谈｜Day 0 · AM｜凯尔希、阿米娅", scene.Title);
            var inherited = await history.GetMessagesAsync(scene.Id);
            Assert.Equal(new[] { oldMessage.Id, trigger.Id }, inherited.Select(m => m.Id));
            await using (var verifyNoCopies = await factory.CreateDbContextAsync())
                Assert.Equal(2, await verifyNoCopies.Messages.CountAsync());

            var guestReply = await history.AddMessageAsync(new Message
            {
                ConversationId = scene.Id,
                RoleId = 2,
                Author = MessageAuthor.Assistant,
                Content = "博士，会议资料已经整理好了。",
                SpeakerNameSnapshot = "阿米娅",
                SpeakerAvatarSnapshot = "A",
                SceneSessionId = scene.SceneSessionId,
                Attachments = [new MessageAttachment { FileName = "会议资料.png" }]
            });
            await using (var db = await factory.CreateDbContextAsync())
            {
                db.MemoryEntries.Add(new MemoryEntry { RoleId = 2, ConversationId = scene.Id, Content = "阿米娅参加会议" });
                await db.SaveChangesAsync();
            }

            var closed = await lifecycle.CloseAsync(scene.Id, "阿米娅参加会议并提交资料。", "散会");

            Assert.Equal(parent.Id, closed.ParentConversationId);
            Assert.Equal(1, closed.MovedMessageCount);
            Assert.Null(await history.GetConversationAsync(scene.Id));
            var merged = await history.GetMessagesAsync(parent.Id);
            var mergedGuest = Assert.Single(merged, m => m.Id == guestReply.Id);
            Assert.Equal("阿米娅", mergedGuest.SpeakerNameSnapshot);
            Assert.Single(mergedGuest.Attachments);
            Assert.NotNull(mergedGuest.SceneSessionId);
            await using var verify = await factory.CreateDbContextAsync();
            Assert.Equal(parent.Id, (await verify.MemoryEntries.SingleAsync(m => m.Content == "阿米娅参加会议")).ConversationId);
            var session = await verify.SceneSessions.SingleAsync();
            Assert.Equal(SceneSessionStatus.Closed, session.Status);
            Assert.Equal("阿米娅参加会议并提交资料。", session.Summary);
            Assert.Null(session.TransientConversationId);
            Assert.NotNull(await verify.Roles.FindAsync(2));
            var participants = await verify.SceneSessionParticipants.OrderBy(p => p.RoleId).ToListAsync();
            Assert.Equal(new[] { 1, 2 }, participants.Select(p => p.RoleId));
            Assert.Equal(SceneParticipantSource.UserIntroduced, participants[1].EntrySource);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task ManualGroupCanNeverBeClosedBySceneLifecycle()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync()) await db.Database.EnsureCreatedAsync();
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var manual = await history.CreateGroupConversationAsync("玩家群聊", [1, 2]);
            var lifecycle = new SceneLifecycleService(factory);
            await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.CloseAsync(manual.Id, "", ""));
            Assert.NotNull(await history.GetConversationAsync(manual.Id));
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task FailedSceneOpenRollsBackPendingKnowledgeRoleMaterialization()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Id = 1, Name = "凯尔希" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Id = 1, Name = "罗德岛设定" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var trigger = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "阿维纳走进会议室"
            });
            var lifecycle = new SceneLifecycleService(factory);
            var draft = new PendingSceneRoleDraft(
                "阿维纳",
                string.Empty,
                "阿维纳负责会议记录。",
                "博士",
                [7],
                [1],
                SceneParticipantSource.UserIntroduced);

            await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.OpenAsync(
                new SceneOpenRequest(
                    parent.Id,
                    1,
                    [(999, SceneParticipantSource.UserIntroduced)],
                    trigger.Id,
                    "会议室",
                    PendingGuests: [draft])));

            await using var verify = await factory.CreateDbContextAsync();
            Assert.False(await verify.Roles.AnyAsync(role => role.Name == "阿维纳"));
            Assert.False(await verify.RoleKnowledgeGroups.AnyAsync());
            Assert.False(await verify.Conversations.AnyAsync(conversation =>
                conversation.Origin == ConversationOrigin.AutoScene));
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task ClosingAutoSceneDeletesTemporaryRoleButKeepsMessageSnapshot()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(
                    new Role { Id = 1, Name = "凯尔希" },
                    new Role { Id = 2, Name = "可露希尔", IsHiddenSceneRole = true });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Id = 1, Name = "罗德岛设定" });
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 2, KnowledgeGroupId = 1 });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var trigger = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "（去技术部找「可露希尔」）"
            });
            var lifecycle = new SceneLifecycleService(factory);
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                1,
                [(2, SceneParticipantSource.UserIntroduced)],
                trigger.Id,
                "技术部"));
            var reply = await history.AddMessageAsync(new Message
            {
                ConversationId = scene.Id,
                RoleId = 2,
                Author = MessageAuthor.Assistant,
                Content = "监控记录已经调出来了。",
                SpeakerNameSnapshot = "可露希尔",
                SceneSessionId = scene.SceneSessionId
            });

            await lifecycle.CloseAsync(scene.Id, "可露希尔协助调取监控。", "场景结束");

            await using var verify = await factory.CreateDbContextAsync();
            Assert.NotNull(await verify.Roles.FindAsync(1));
            Assert.Null(await verify.Roles.FindAsync(2));
            Assert.False(await verify.RoleKnowledgeGroups.AnyAsync(binding => binding.RoleId == 2));
            var merged = await verify.Messages.SingleAsync(message => message.Id == reply.Id);
            Assert.Equal(parent.Id, merged.ConversationId);
            Assert.Equal("可露希尔", merged.SpeakerNameSnapshot);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task ParticipantExitKeepsTemporaryRoleForReentryAndSceneCloseCleansIt()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(
                    new Role { Id = 1, Name = "凯尔希" },
                    new Role { Id = 2, Name = "阿米娅", IsHiddenSceneRole = true },
                    new Role { Id = 3, Name = "用户创建角色" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Id = 1, Name = "罗德岛设定" });
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 2, KnowledgeGroupId = 1 });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var trigger = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "（会议开始）"
            });
            var lifecycle = new SceneLifecycleService(factory);
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                1,
                [
                    (2, SceneParticipantSource.AiIntroduced),
                    (3, SceneParticipantSource.UserIntroduced)
                ],
                trigger.Id,
                "会议室"));
            var temporaryReply = await history.AddMessageAsync(new Message
            {
                ConversationId = scene.Id,
                RoleId = 2,
                Author = MessageAuthor.Assistant,
                Content = "行动资料已经准备好了。",
                SpeakerNameSnapshot = "阿米娅",
                SceneSessionId = scene.SceneSessionId
            });
            await using (var db = await factory.CreateDbContextAsync())
            {
                db.MemoryEntries.Add(new MemoryEntry
                {
                    RoleId = 2,
                    ConversationId = scene.Id,
                    Content = "阿米娅参加行动会议"
                });
                await db.SaveChangesAsync();
            }

            await lifecycle.RemoveParticipantAsync(scene.Id, 2);

            await using (var afterTemporaryExit = await factory.CreateDbContextAsync())
            {
                Assert.NotNull(await afterTemporaryExit.Roles.FindAsync(2));
                Assert.NotNull(await afterTemporaryExit.Roles.FindAsync(3));
                Assert.True(await afterTemporaryExit.RoleKnowledgeGroups.AnyAsync(binding => binding.RoleId == 2));
                Assert.True(await afterTemporaryExit.MemoryEntries.AnyAsync(memory => memory.RoleId == 2));
                Assert.Equal(SceneParticipantPresence.Left,
                    (await afterTemporaryExit.ConversationMembers.SingleAsync(member =>
                        member.ConversationId == scene.Id && member.RoleId == 2)).Presence);
                Assert.NotNull((await afterTemporaryExit.SceneSessionParticipants.SingleAsync(participant =>
                    participant.SceneSessionId == scene.SceneSessionId && participant.RoleId == 2)).LeftAt);
                var preservedMessage = await afterTemporaryExit.Messages.SingleAsync(message => message.Id == temporaryReply.Id);
                Assert.Equal("阿米娅", preservedMessage.SpeakerNameSnapshot);
            }

            await lifecycle.AddParticipantAsync(scene.Id, 2, SceneParticipantSource.AiIntroduced);
            await using (var afterReentry = await factory.CreateDbContextAsync())
            {
                Assert.Equal(SceneParticipantPresence.Present,
                    (await afterReentry.ConversationMembers.SingleAsync(member =>
                        member.ConversationId == scene.Id && member.RoleId == 2)).Presence);
                Assert.Null((await afterReentry.SceneSessionParticipants.SingleAsync(participant =>
                    participant.SceneSessionId == scene.SceneSessionId && participant.RoleId == 2)).LeftAt);
            }

            await lifecycle.RemoveParticipantAsync(scene.Id, 2);
            await lifecycle.RemoveParticipantAsync(scene.Id, 3);
            await lifecycle.CloseAsync(scene.Id, "会议结束。", "散会");

            await using var closed = await factory.CreateDbContextAsync();
            Assert.NotNull(await closed.Roles.FindAsync(1));
            Assert.NotNull(await closed.Roles.FindAsync(3));
            Assert.Null(await closed.Roles.FindAsync(2));
            Assert.False(await closed.RoleKnowledgeGroups.AnyAsync(binding => binding.RoleId == 2));
            Assert.False(await closed.MemoryEntries.AnyAsync(memory => memory.RoleId == 2));
            Assert.Equal(parent.Id, (await closed.Messages.SingleAsync(message => message.Id == temporaryReply.Id)).ConversationId);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task ContinuousTransitionMutatesActiveSceneWithCarriedAndEnteringRoles()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(
                    new Role { Id = 1, Name = "凯尔希" },
                    new Role { Id = 2, Name = "阿米娅", IsHiddenSceneRole = true },
                    new Role { Id = 3, Name = "可露希尔" });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var trigger = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "（阿米娅走进会议室）"
            });
            var lifecycle = new SceneLifecycleService(factory);
            var oldScene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                1,
                [(2, SceneParticipantSource.AiIntroduced)],
                trigger.Id,
                "会议室",
                SceneName: "行动会议"));
            await history.AddMessageAsync(new Message
            {
                ConversationId = oldScene.Id,
                RoleId = 2,
                Author = MessageAuthor.Assistant,
                Content = "行动资料已经确认。",
                SceneSessionId = oldScene.SceneSessionId,
                SpeakerNameSnapshot = "阿米娅"
            });

            var newScene = await lifecycle.TransitionAsync(new SceneTransitionRequest(
                oldScene.Id,
                [(3, SceneParticipantSource.UserIntroduced)],
                Array.Empty<int>(),
                "休息室",
                "休息室休息",
                "新角色加入并转换地点"));

            Assert.Equal(oldScene.Id, newScene.Id);
            Assert.NotNull(await history.GetConversationAsync(oldScene.Id));
            Assert.Equal("休息室", newScene.SceneLocation);
            Assert.Equal("休息室休息", newScene.SceneName);
            Assert.Contains("休息室休息｜Day 0 · AM｜凯尔希、阿米娅、可露希尔", newScene.Title);
            Assert.Equal(
                [1, 2, 3],
                (await history.GetMembersAsync(newScene.Id)).Select(member => member.RoleId));

            await using var verify = await factory.CreateDbContextAsync();
            var sessions = await verify.SceneSessions.OrderBy(session => session.Id).ToListAsync();
            var session = Assert.Single(sessions);
            Assert.Equal(SceneSessionStatus.Active, session.Status);
            Assert.Equal("休息室", session.Location);
            Assert.Equal("休息室休息", session.SceneName);
            var story = await verify.StorySessions.SingleAsync();
            Assert.Equal(newScene.Id, story.ActiveSceneConversationId);
            Assert.Equal(session.Id, story.ActiveSceneSessionId);
            Assert.Equal(session.Id, (await verify.Roles.FindAsync(2))!.CreatedForSceneSessionId);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task SharedTimelineRejectsASecondSimultaneousScene()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(
                    new Role { Id = 1, Name = "凯尔希" },
                    new Role { Id = 2, Name = "阿米娅", IsHiddenSceneRole = true },
                    new Role { Id = 3, Name = "陈" });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var firstParent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var secondParent = await history.CreateConversationAsync(3, "陈私聊");
            var firstTrigger = await history.AddMessageAsync(new Message
            {
                ConversationId = firstParent.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "（开始早会）"
            });
            var secondTrigger = await history.AddMessageAsync(new Message
            {
                ConversationId = secondParent.Id,
                RoleId = 3,
                Author = MessageAuthor.User,
                Content = "（参加行动会议）"
            });
            var lifecycle = new SceneLifecycleService(factory);
            var firstScene = await lifecycle.OpenAsync(new SceneOpenRequest(
                firstParent.Id, 1, [(2, SceneParticipantSource.AiIntroduced)], firstTrigger.Id, "会议室"));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.OpenAsync(new SceneOpenRequest(
                secondParent.Id, 3, [(2, SceneParticipantSource.AiIntroduced)], secondTrigger.Id, "指挥室")));
            Assert.Contains("已有活动场景", error.Message);

            await lifecycle.RemoveParticipantAsync(firstScene.Id, 2);
            await using (var afterFirstExit = await factory.CreateDbContextAsync())
            {
                Assert.NotNull(await afterFirstExit.Roles.FindAsync(2));
                Assert.NotNull(await afterFirstExit.Roles.FindAsync(1));
                Assert.NotNull(await afterFirstExit.Roles.FindAsync(3));
            }

            await lifecycle.CloseAsync(firstScene.Id, "早会结束。", "散会");
            await using var afterClose = await factory.CreateDbContextAsync();
            Assert.Null(await afterClose.Roles.FindAsync(2));
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task HiddenKnowledgeRoleIsExcludedFromRoleLibraryButStillResolvable()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync()) await db.Database.EnsureCreatedAsync();
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var visible = await roles.CreateAsync(new Role { Name = "凯尔希" });
            var hidden = await roles.CreateAsync(new Role { Name = "缪尔赛思", IsHiddenSceneRole = true, SceneSourceDocumentIds = "7" });
            Assert.Equal(new[] { visible.Id }, (await roles.GetAllAsync()).Select(r => r.Id));
            Assert.Contains((await roles.GetAllIncludingHiddenAsync()), r => r.Id == hidden.Id);
            Assert.Equal("缪尔赛思", (await roles.GetAsync(hidden.Id))!.Name);
        }
        finally { Delete(path); }
    }

    [Fact]
    public void DirectorJsonPreservesTargetOrderAndRejectsInvalidJson()
    {
        var decision = SceneDirectorService.ParseDecision(
            "```json\n{\"action\":\"open\",\"enteringRoleIds\":[2,3],\"leavingRoleIds\":[],\"targetRoleIds\":[3,2],\"location\":\"会议室\",\"reason\":\"看向她们\"}\n```", false);
        Assert.NotNull(decision);
        Assert.Equal(SceneAction.Open, decision!.Action);
        Assert.Equal(new[] { 3, 2 }, decision.TargetRoleIds);
        Assert.Equal("会议室", decision.Location);
        Assert.Null(SceneDirectorService.ParseDecision("不是JSON", false));
        Assert.Equal(SceneAction.Open, SceneDirectorService.ParseDecision(
            "{\"action\":\"enter\",\"enteringRoleIds\":[2]}", false)!.Action);
        Assert.Equal([2, 3], SceneDirectorService.ParseDecision(
            "{\"action\":\"open\",\"enteringRoleIds\":[\"2\",3,\"invalid\",3]}", false)!.EnteringRoleIds);
        Assert.True(SceneDirectorService.IsExplicitSceneClosure("（会议结束，其他人都走了，只剩我和凯尔希）"));
        Assert.False(SceneDirectorService.IsExplicitSceneClosure("会议还在继续，我看向凯尔希"));
        Assert.Empty(SceneDirectorService.FindGroundedRoleNames(
            "去技术部找可露希尔",
            ["可露希尔负责技术部。"]));
        Assert.Equal(["可露希尔", "阿米娅"], SceneDirectorService.FindGroundedRoleNames(
            "去找「可露希尔」，再邀请「阿米娅」",
            ["可露希尔负责技术部。", "阿米娅在指挥室。"]));
        Assert.Empty(SceneDirectorService.FindGroundedRoleNames(
            "去找「不存在的角色」",
            ["可露希尔负责技术部。"]));
        Assert.True(SceneDirectorService.ShouldConsiderAutomaticKnowledgeIntroduction(
            "凯尔希此前安排博士参加早会。",
            "（出门开早会）"));
        Assert.True(SceneDirectorService.ShouldConsiderAutomaticKnowledgeIntroduction(
            "角色已经带着文件来到会议室。",
            "继续"));
        Assert.False(SceneDirectorService.ShouldConsiderAutomaticKnowledgeIntroduction(
            "凯尔希正在办公室批阅文件。",
            "继续"));
        Assert.True(SceneDirectorService.TryInferLocationTransition("去休息室？", "办公室", out var restRoom));
        Assert.Equal("休息室", restRoom);
        Assert.False(SceneDirectorService.TryInferLocationTransition("还在休息室坐着", "休息室", out _));
        Assert.False(SceneDirectorService.TryInferLocationTransition("回忆休息室发生的事", "办公室", out _));

        var evidence = new[]
        {
            new KnowledgeHit
            {
                DocumentId = 1,
                DocumentTitle = "阿米娅角色资料",
                Content = "阿米娅负责行动会议、任务地图和巡逻编队安排。"
            },
            new KnowledgeHit
            {
                DocumentId = 2,
                DocumentTitle = "医疗部值班记录",
                Content = "华法琳负责医疗检查。"
            }
        };
        var automaticNames = SceneDirectorService.ParseAutomaticKnowledgeRoleNames(
            "{\"action\":\"open\",\"enteringKnowledgeRoleNames\":[\"阿米娅队长\",\"凯尔希医生\",\"医疗部\",\"不存在的角色\"]}",
            evidence,
            new HashSet<string>(["凯尔希"], StringComparer.OrdinalIgnoreCase));
        Assert.Equal(["阿米娅"], automaticNames);
        Assert.Empty(SceneDirectorService.ParseAutomaticKnowledgeRoleNames(
            "{\"action\":\"open\",\"enteringKnowledgeRoleNames\":[\"不存在的角色\"]}",
            evidence));
    }

    [Theory]
    [InlineData("她推开会议室的门，阿米娅已经在桌边等候。")]
    [InlineData("阿米娅推门而入，随即加入讨论。")]
    [InlineData("办公室的工作结束后，两人来到会议室，早会正式开始。")]
    public void AssistantCompletedSceneActionsTriggerLocalFallback(string text)
    {
        Assert.True(SceneDirectorService.ShouldAnalyzeAssistantSceneCue(text, "办公室"));
    }

    [Theory]
    [InlineData("她计划明天去会议室找阿米娅。")]
    [InlineData("她回想起阿米娅推门而入的那次会议。")]
    [InlineData("如果有人加入讨论，事情也许会简单些。")]
    [InlineData("她提到会议室，然后继续整理文件。")]
    public void AssistantPlansAndRecollectionsDoNotTriggerSceneFallback(string text)
    {
        Assert.False(SceneDirectorService.ShouldAnalyzeAssistantSceneCue(text, "办公室"));
    }

    [Fact]
    public async Task DirectorOpensForRoleEntryLocationTransitionOrBoth()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(
                    new Role { Id = 1, Name = "凯尔希" },
                    new Role { Id = 2, Name = "阿米娅" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(factory, new ZeroEmbeddingService(), vectors,
                NullLogger<KnowledgeService>.Instance);
            var director = new SceneDirectorService(
                new FixedConfigurationService(new AiSettings()), history, roles, knowledge,
                NullLogger<SceneDirectorService>.Instance);
            var mainRole = (await roles.GetAsync(1))!;

            var roleOnly = await director.PlanPrivateAsync(parent, mainRole, "（阿米娅走进来）");
            Assert.Equal(SceneRoutingAction.OpenAutoScene, roleOnly.Routing);
            Assert.Equal([2], roleOnly.EnteringRoles.Select(role => role.ExistingRoleId));

            var locationOnly = await director.PlanPrivateAsync(parent, mainRole, "去休息室？");
            Assert.Equal(SceneRoutingAction.StayPrivate, locationOnly.Routing);
            Assert.Equal(SceneBoundaryKind.ContinuousChange, locationOnly.Boundary);
            Assert.Empty(locationOnly.EnteringRoles);
            Assert.Equal("休息室", locationOnly.Location);
            Assert.Equal("休息室休息", locationOnly.SceneName);

            var both = await director.PlanPrivateAsync(parent, mainRole, "（阿米娅来到休息室）");
            Assert.Equal(SceneRoutingAction.OpenAutoScene, both.Routing);
            Assert.Equal([2], both.EnteringRoles.Select(role => role.ExistingRoleId));
            Assert.Equal("休息室", both.Location);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task PrivateLocationTransitionStaysPrivateAndUpdatesSceneContext()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Id = 1, Name = "凯尔希", UserPersona = "博士" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(factory, new ZeroEmbeddingService(), vectors,
                NullLogger<KnowledgeService>.Instance);
            var director = new SceneDirectorService(
                new FixedConfigurationService(new AiSettings()), history, roles, knowledge,
                NullLogger<SceneDirectorService>.Instance);
            var plan = await director.PlanPrivateAsync(
                parent,
                (await roles.GetAsync(1))!,
                "去休息室？");
            Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
            Assert.Equal(SceneBoundaryKind.ContinuousChange, plan.Boundary);

            var updated = await history.UpdatePrivateSceneAsync(
                parent.Id,
                plan.SceneName,
                plan.Location);
            Assert.Equal(parent.Id, updated.Id);
            Assert.Equal(ConversationType.Private, updated.Type);
            Assert.Equal("休息室", updated.SceneLocation);
            Assert.Equal("休息室休息", updated.SceneName);
            Assert.Empty(await history.GetMembersAsync(updated.Id));
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task MarkedKnowledgeRoleCanBeCreatedFromMainRolesKnowledgeGroup()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Name = "凯尔希", UserPersona = "博士" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Name = "罗德岛设定" });
                await db.SaveChangesAsync();
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 });
                db.KnowledgeDocuments.Add(new KnowledgeDocument
                {
                    Id = 1,
                    GroupId = 1,
                    Title = "可露希尔角色资料",
                    FileName = "可露希尔.md",
                    FileType = "md"
                });
                db.KnowledgeChunks.Add(new KnowledgeChunk
                {
                    DocumentId = 1,
                    ChunkIndex = 0,
                    ExternalId = "knowledge:1:0",
                    Content = "可露希尔是罗德岛工程部的重要成员，常在技术部维护终端和监控设备。"
                });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(factory, new ZeroEmbeddingService(), vectors,
                NullLogger<KnowledgeService>.Instance);
            var director = new SceneDirectorService(
                new FixedConfigurationService(new AiSettings()), history, roles, knowledge, NullLogger<SceneDirectorService>.Instance);

            var decision = await director.AnalyzePrivateAsync(
                parent,
                (await roles.GetAsync(1))!,
                "（去技术部找「可露希尔」看监控）");

            Assert.Equal(SceneAction.Open, decision.Action);
            var hidden = Assert.Single(await roles.GetAllIncludingHiddenAsync(), role => role.IsHiddenSceneRole);
            Assert.Equal("可露希尔", hidden.Name);
            Assert.Equal(new[] { hidden.Id }, decision.EnteringRoleIds);
            Assert.Equal(new[] { 1 }, await roles.GetKnowledgeGroupIdsAsync(hidden.Id));
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task RoleResolutionUsesExactIdentityEvidenceInsteadOfVectorSimilarity()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(
                    new Role { Id = 1, Name = "凯尔希" },
                    new Role { Id = 2, Name = "阿米娅" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Id = 1, Name = "罗德岛设定" });
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 });
                db.KnowledgeDocuments.AddRange(
                    new KnowledgeDocument
                    {
                        Id = 1,
                        GroupId = 1,
                        Title = "阿维纳角色资料",
                        FileName = "阿维纳.md",
                        FileType = "md"
                    },
                    new KnowledgeDocument
                    {
                        Id = 2,
                        GroupId = 1,
                        Title = "会议纪要",
                        FileName = "会议纪要.md",
                        FileType = "md"
                    });
                db.KnowledgeChunks.Add(new KnowledgeChunk
                {
                    DocumentId = 2,
                    ChunkIndex = 0,
                    ExternalId = "knowledge:2:0",
                    Content = "有人顺带提到过杜撰者这个名字。"
                });
                await db.SaveChangesAsync();
            }

            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var vectors = new SqliteVectorStore(
                NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(
                factory,
                new ZeroEmbeddingService(),
                vectors,
                NullLogger<KnowledgeService>.Instance);
            var resolver = new GroundedRoleReferenceResolver(roles, knowledge);
            var mainRole = (await roles.GetAsync(1))!;

            var userExisting = await resolver.ResolveAsync(
                mainRole,
                ["阿米娅"],
                SceneDecisionAuthor.User);
            var assistantExisting = await resolver.ResolveAsync(
                mainRole,
                ["阿米娅"],
                SceneDecisionAuthor.Assistant);
            var groundedUnknown = await resolver.ResolveAsync(
                mainRole,
                ["阿维纳"],
                SceneDecisionAuthor.Assistant);
            var incidentalUnknown = await resolver.ResolveAsync(
                mainRole,
                ["杜撰者"],
                SceneDecisionAuthor.Assistant);

            Assert.Equal(2, Assert.Single(userExisting.Resolved).ExistingRoleId);
            Assert.Equal(["阿米娅"], assistantExisting.Unresolved);
            Assert.True(Assert.Single(groundedUnknown.Resolved).RequiresMaterialization);
            Assert.Equal(["杜撰者"], incidentalUnknown.Unresolved);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task ValidatedScenePlanSurvivesPrivateEntryRosterExpansionAndContinuousRename()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(
                    new Role { Id = 1, Name = "凯尔希", UserPersona = "博士" },
                    new Role { Id = 2, Name = "阿米娅" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Id = 1, Name = "罗德岛设定" });
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 });
                db.KnowledgeDocuments.Add(new KnowledgeDocument
                {
                    Id = 1,
                    GroupId = 1,
                    Title = "阿维纳角色资料",
                    FileName = "阿维纳.md",
                    FileType = "md"
                });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var vectors = new SqliteVectorStore(
                NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(
                factory,
                new ZeroEmbeddingService(),
                vectors,
                NullLogger<KnowledgeService>.Instance);
            var resolver = new GroundedRoleReferenceResolver(roles, knowledge);
            var director = new SceneDirectorService(
                new FixedConfigurationService(new AiSettings()),
                history,
                roles,
                knowledge,
                NullLogger<SceneDirectorService>.Instance,
                resolver);
            var lifecycle = new SceneLifecycleService(factory);
            var mainRole = (await roles.GetAsync(1))!;
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");

            var privateMove = await director.PlanPrivateAsync(parent, mainRole, "去基建部办公室。 ");
            Assert.Equal(SceneRoutingAction.StayPrivate, privateMove.Routing);
            parent = await history.UpdatePrivateSceneAsync(
                parent.Id,
                privateMove.SceneName,
                privateMove.Location);

            var openPlan = await director.PlanPrivateAsync(parent, mainRole, "阿米娅走进来加入讨论。 ");
            Assert.Equal(SceneRoutingAction.OpenAutoScene, openPlan.Routing);
            var trigger = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "阿米娅走进来加入讨论。"
            });
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                mainRole.Id,
                [(2, SceneParticipantSource.UserIntroduced)],
                trigger.Id,
                openPlan.Location,
                SceneName: openPlan.SceneName));

            var expandPlan = await director.PlanSceneAsync(
                scene,
                "阿维纳走进会议室。我看向阿米娅和阿维纳，请她们一起判断。 ");
            Assert.Contains(expandPlan.EnteringRoles, role => role.Name == "阿维纳" && role.RequiresMaterialization);
            Assert.Contains(expandPlan.AddressedRoles, role => role.Name == "阿米娅");
            Assert.Contains(expandPlan.AddressedRoles, role => role.Name == "阿维纳");
            var drafts = await resolver.PrepareMaterializationAsync(
                mainRole,
                expandPlan.EnteringRoles,
                SceneParticipantSource.UserIntroduced);
            var expanded = await lifecycle.TransitionAsync(new SceneTransitionRequest(
                scene.Id,
                Array.Empty<(int RoleId, SceneParticipantSource Source)>(),
                expandPlan.LeavingRoleIds,
                expandPlan.Location,
                expandPlan.SceneName,
                expandPlan.Reason,
                drafts));
            var expandedSnapshot = await lifecycle.GetPresentationAsync(expanded.Id);
            Assert.Equal(scene.Id, expanded.Id);
            Assert.Equal(["凯尔希", "阿米娅", "阿维纳"],
                expandedSnapshot.Participants.Select(participant => participant.Name));

            var renamePlan = await director.PlanSceneAsync(expanded, "大家一起转到医疗部开会。 ");
            Assert.Equal(SceneBoundaryKind.ContinuousChange, renamePlan.Boundary);
            var renamed = await lifecycle.TransitionAsync(new SceneTransitionRequest(
                expanded.Id,
                Array.Empty<(int RoleId, SceneParticipantSource Source)>(),
                renamePlan.LeavingRoleIds,
                renamePlan.Location,
                renamePlan.SceneName,
                renamePlan.Reason));
            Assert.Equal(expanded.Id, renamed.Id);
            Assert.Equal("医疗部", renamed.SceneLocation);
            Assert.Contains("医疗部会议", renamed.Title);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task AssistantKnowledgeMeetingDefersTemporaryRoleUntilMaterialization()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Name = "凯尔希", UserPersona = "博士" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Name = "罗德岛设定" });
                await db.SaveChangesAsync();
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 });
                db.KnowledgeDocuments.Add(new KnowledgeDocument
                {
                    Id = 1,
                    GroupId = 1,
                    Title = "阿米娅角色资料",
                    FileName = "阿米娅.md",
                    FileType = "md"
                });
                db.KnowledgeChunks.Add(new KnowledgeChunk
                {
                    DocumentId = 1,
                    ChunkIndex = 0,
                    ExternalId = "knowledge:1:0",
                    Content = "阿米娅是行动会议的负责人，会提前抵达会议室准备任务地图，并向博士汇报早会安排。"
                });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(factory, new ZeroEmbeddingService(), vectors,
                NullLogger<KnowledgeService>.Instance);
            await vectors.UpsertAsync(new VectorRecord
            {
                Id = "knowledge:1:0",
                Scope = "knowledge",
                Content = "阿米娅是行动会议的负责人，会提前抵达会议室准备任务地图，并向博士汇报早会安排。",
                Embedding = new[] { 1f, 0f },
                Metadata = new() { ["documentId"] = "1", ["index"] = "0" }
            });
            var director = new SceneDirectorService(
                new FixedConfigurationService(new AiSettings { EnableKnowledgeBase = true, KnowledgeMinScore = 0 }),
                history,
                roles,
                knowledge,
                NullLogger<SceneDirectorService>.Instance);

            // No API key: deterministic recovery proposes the knowledge role, but
            // assistant-authored proposals must not create it before confirmation.
            var decision = await director.AnalyzeAssistantPrivateAsync(
                parent,
                (await roles.GetAsync(1))!,
                "现在开始早会，负责人已经准备好任务地图。");

            Assert.Equal(SceneAction.Open, decision.Action);
            Assert.Empty(decision.EnteringRoleIds);
            Assert.Equal(new[] { "阿米娅" }, decision.PendingKnowledgeRoleNames);
            Assert.DoesNotContain(await roles.GetAllIncludingHiddenAsync(), role => role.IsHiddenSceneRole);

            var materialized = await director.MaterializeKnowledgeRolesAsync(
                (await roles.GetAsync(1))!,
                decision.PendingKnowledgeRoleNames!);

            var hidden = Assert.Single(materialized);
            Assert.Equal("阿米娅", hidden.Name);
            Assert.True(hidden.IsHiddenSceneRole);
            Assert.Equal("会议室", decision.Location);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task UnmarkedKnowledgeNameDoesNotCreateRoleButExplicitLocationStillOpensScene()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Name = "凯尔希", UserPersona = "博士" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Name = "罗德岛设定" });
                await db.SaveChangesAsync();
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 });
                db.KnowledgeDocuments.Add(new KnowledgeDocument
                {
                    Id = 1,
                    GroupId = 1,
                    Title = "可露希尔角色资料",
                    FileName = "可露希尔.md",
                    FileType = "md"
                });
                db.KnowledgeChunks.Add(new KnowledgeChunk
                {
                    DocumentId = 1,
                    ChunkIndex = 0,
                    ExternalId = "knowledge:1:0",
                    Content = "可露希尔负责技术部终端、监控和工程设备维护。"
                });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(factory, new ZeroEmbeddingService(), vectors,
                NullLogger<KnowledgeService>.Instance);
            var director = new SceneDirectorService(
                new FixedConfigurationService(new AiSettings()), history, roles, knowledge,
                NullLogger<SceneDirectorService>.Instance);

            var decision = await director.AnalyzePrivateAsync(
                parent,
                (await roles.GetAsync(1))!,
                "（去技术部找可露希尔看监控）");

            Assert.Equal(SceneAction.Open, decision.Action);
            Assert.Empty(decision.EnteringRoleIds);
            Assert.Equal("技术部", decision.Location);
            Assert.DoesNotContain(await roles.GetAllIncludingHiddenAsync(), role => role.IsHiddenSceneRole);

            var markedButNotEntering = await director.AnalyzePrivateAsync(
                parent,
                (await roles.GetAsync(1))!,
                "「可露希尔」的档案记录了什么？");

            Assert.Equal(SceneAction.None, markedButNotEntering.Action);
            Assert.DoesNotContain(await roles.GetAllIncludingHiddenAsync(), role => role.IsHiddenSceneRole);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task PrivateSendCreatesAndNavigatesToAutoSceneForMarkedKnowledgeRole()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Name = "凯尔希", UserPersona = "博士" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Name = "罗德岛设定" });
                await db.SaveChangesAsync();
                db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 });
                db.KnowledgeDocuments.Add(new KnowledgeDocument
                {
                    Id = 1,
                    GroupId = 1,
                    Title = "可露希尔角色资料",
                    FileName = "可露希尔.md",
                    FileType = "md"
                });
                db.KnowledgeChunks.Add(new KnowledgeChunk
                {
                    DocumentId = 1,
                    ChunkIndex = 0,
                    ExternalId = "knowledge:1:0",
                    Content = "可露希尔负责技术部终端、监控和工程设备维护。"
                });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var parent = await history.CreateConversationAsync(1, "凯尔希私聊");
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(factory, new ZeroEmbeddingService(), vectors,
                NullLogger<KnowledgeService>.Instance);
            var director = new SceneDirectorService(
                new FixedConfigurationService(new AiSettings()), history, roles, knowledge,
                NullLogger<SceneDirectorService>.Instance);
            var lifecycle = new SceneLifecycleService(factory);
            var groupChat = new RecordingGroupChatService(history);
            using var services = new ServiceCollection()
                .AddSingleton<ISceneDirectorService>(director)
                .AddSingleton<ISceneLifecycleService>(lifecycle)
                .AddSingleton<IRoleReferenceResolver>(new GroundedRoleReferenceResolver(roles, knowledge))
                .AddSingleton<IGroupChatService>(groupChat)
                .BuildServiceProvider();
            var chat = new ChatOrchestrator(
                new FixedConfigurationService(new AiSettings
                {
                    ApiKey = "test-key",
                    ChatModel = "test-model",
                    ApiBaseUrl = "https://example.com/v1"
                }),
                history,
                roles,
                new NoopMemoryService(),
                knowledge,
                services,
                NullLogger<ChatOrchestrator>.Instance);

            var reply = await chat.SendAsync(
                parent.Id,
                "（去技术部找「可露希尔」看监控）",
                confirmSceneOpenAsync: (_, _) => Task.FromResult(true));

            Assert.Equal(1, groupChat.CallCount);
            Assert.NotNull(reply.NavigateToConversationId);
            var scene = (await history.GetConversationAsync(reply.NavigateToConversationId!.Value))!;
            Assert.Equal(ConversationOrigin.AutoScene, scene.Origin);
            Assert.Equal(parent.Id, scene.ParentConversationId);
            Assert.Contains("技术部", scene.Title);
            Assert.Contains("Day 0 · AM", scene.Title);
            Assert.Contains("凯尔希、可露希尔", scene.Title);
            var memberRoles = await history.GetMembersAsync(scene.Id);
            Assert.Equal(2, memberRoles.Count);
            var hidden = Assert.Single(await roles.GetAllIncludingHiddenAsync(), role => role.IsHiddenSceneRole);
            Assert.Contains(memberRoles, member => member.RoleId == hidden.Id);
        }
        finally { Delete(path); }
    }


    [Fact]
    public async Task DeletingMainRoleWithActiveSceneClearsStoryLockAndAllowsSameNameRecreation()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            int mainRoleId;
            int guestRoleId;
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                var mainRole = new Role { Name = "凯尔希" };
                var guestRole = new Role { Name = "阿米娅" };
                db.Roles.AddRange(mainRole, guestRole);
                await db.SaveChangesAsync();
                mainRoleId = mainRole.Id;
                guestRoleId = guestRole.Id;
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var lifecycle = new SceneLifecycleService(factory);
            var parent = await history.CreateConversationAsync(mainRoleId, "凯尔希私聊");
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                mainRoleId,
                [(guestRoleId, SceneParticipantSource.UserIntroduced)],
                0,
                "会议室",
                SceneName: "作战会议"));

            await using (var beforeDelete = await factory.CreateDbContextAsync())
            {
                var story = await beforeDelete.StorySessions.SingleAsync();
                Assert.Equal(scene.Id, story.ActiveSceneConversationId);
                Assert.Equal(scene.SceneSessionId, story.ActiveSceneSessionId);
            }

            var roles = new RoleService(factory, NullLogger<RoleService>.Instance, sceneLifecycle: lifecycle);
            await roles.DeleteAsync(mainRoleId);

            await using var verify = await factory.CreateDbContextAsync();
            Assert.Null(await verify.Roles.FindAsync(mainRoleId));
            Assert.NotNull(await verify.Roles.FindAsync(guestRoleId));
            Assert.Null(await history.GetConversationAsync(parent.Id));
            Assert.Null(await history.GetConversationAsync(scene.Id));
            var storyAfterDelete = await verify.StorySessions.SingleAsync();
            Assert.Null(storyAfterDelete.ActiveSceneConversationId);
            Assert.Null(storyAfterDelete.ActiveSceneSessionId);
            var session = await verify.SceneSessions.SingleAsync();
            Assert.Equal(SceneSessionStatus.Closed, session.Status);
            Assert.Null(session.TransientConversationId);

            var recreated = await roles.CreateAsync(new Role { Name = "凯尔希" });
            var newConversation = await history.CreateConversationAsync(recreated.Id, "新凯尔希私聊");
            var runtime = new StoryRuntimeService(factory);
            Assert.Null((await runtime.GetOrCreateAsync()).ActiveSceneConversationId);
            var turn = await runtime.StartTurnAsync(newConversation.Id);
            Assert.Equal(ConversationType.Private, (await history.GetConversationAsync(newConversation.Id))!.Type);
            Assert.Equal(newConversation.Id, turn.ConversationId);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task DeletingGuestFromActiveSceneKeepsSceneOpenAndRefreshesSceneState()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            int mainRoleId;
            int guestRoleId;
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                var mainRole = new Role { Name = "凯尔希" };
                var guestRole = new Role { Name = "阿米娅" };
                db.Roles.AddRange(mainRole, guestRole);
                await db.SaveChangesAsync();
                mainRoleId = mainRole.Id;
                guestRoleId = guestRole.Id;
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var lifecycle = new SceneLifecycleService(factory);
            var parent = await history.CreateConversationAsync(mainRoleId, "凯尔希私聊");
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                mainRoleId,
                [(guestRoleId, SceneParticipantSource.UserIntroduced)],
                0,
                "会议室",
                SceneName: "作战会议"));

            var roles = new RoleService(factory, NullLogger<RoleService>.Instance, sceneLifecycle: lifecycle);
            await roles.DeleteAsync(guestRoleId);

            await using var verify = await factory.CreateDbContextAsync();
            Assert.Null(await verify.Roles.FindAsync(guestRoleId));
            Assert.NotNull(await verify.Roles.FindAsync(mainRoleId));
            Assert.NotNull(await history.GetConversationAsync(scene.Id));
            var members = await history.GetMembersAsync(scene.Id);
            Assert.Equal([mainRoleId], members.Select(member => member.RoleId));
            Assert.DoesNotContain("阿米娅", (await history.GetConversationAsync(scene.Id))!.Title);
            var story = await verify.StorySessions.SingleAsync();
            Assert.Equal(scene.Id, story.ActiveSceneConversationId);
            var session = await verify.SceneSessions.SingleAsync();
            Assert.Equal(SceneSessionStatus.Active, session.Status);
            var guestParticipant = await verify.SceneSessionParticipants.SingleAsync(participant => participant.RoleId == guestRoleId);
            Assert.NotNull(guestParticipant.LeftAt);
            var runtime = new StoryRuntimeService(factory);
            var turn = await runtime.StartTurnAsync(scene.Id);
            Assert.Equal(scene.Id, turn.ConversationId);
        }
        finally { Delete(path); }
    }

    [Fact]
    public async Task DeletingParentPrivateConversationClosesItsActiveAutoSceneAndClearsStoryLock()
    {
        var path = NewPath();
        try
        {
            var factory = new Factory(path);
            int mainRoleId;
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                var mainRole = new Role { Name = "凯尔希" };
                db.Roles.Add(mainRole);
                await db.SaveChangesAsync();
                mainRoleId = mainRole.Id;
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var lifecycle = new SceneLifecycleService(factory);
            var parent = await history.CreateConversationAsync(mainRoleId, "凯尔希私聊");
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(
                parent.Id,
                mainRoleId,
                Array.Empty<(int RoleId, SceneParticipantSource Source)>(),
                0,
                "办公室",
                SceneName: "办公室会谈"));

            var historyWithSceneCleanup = new ChatHistoryService(
                factory,
                NullLogger<ChatHistoryService>.Instance,
                sceneLifecycle: lifecycle);
            await historyWithSceneCleanup.DeleteConversationAsync(parent.Id);

            Assert.Null(await history.GetConversationAsync(parent.Id));
            Assert.Null(await history.GetConversationAsync(scene.Id));
            await using var verify = await factory.CreateDbContextAsync();
            var story = await verify.StorySessions.SingleAsync();
            Assert.Null(story.ActiveSceneConversationId);
            Assert.Null(story.ActiveSceneSessionId);
            var session = await verify.SceneSessions.SingleAsync();
            Assert.Equal(SceneSessionStatus.Closed, session.Status);
            Assert.Null(session.TransientConversationId);
        }
        finally { Delete(path); }
    }


    [Fact]
    public async Task SceneMigrationUpgradesOldTablesIdempotently()
    {
        var path = NewPath();
        try
        {
            await using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                await connection.OpenAsync();
                foreach (var sql in new[]
                {
                    "CREATE TABLE Roles (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL);",
                    "CREATE TABLE Conversations (Id INTEGER PRIMARY KEY, RoleId INTEGER NULL, Type INTEGER NOT NULL DEFAULT 0);",
                    "CREATE TABLE Messages (Id INTEGER PRIMARY KEY, ConversationId INTEGER NOT NULL, RoleId INTEGER NOT NULL);",
                    "CREATE TABLE ConversationMembers (Id INTEGER PRIMARY KEY, ConversationId INTEGER NOT NULL, RoleId INTEGER NOT NULL);"
                })
                {
                    await using var command = new SqliteCommand(sql, connection);
                    await command.ExecuteNonQueryAsync();
                }
            }
            var factory = new Factory(path);
            await using var db = await factory.CreateDbContextAsync();
            await InfrastructureModule.MigrateSceneSessionsAsync(db, CancellationToken.None);
            await InfrastructureModule.MigrateSceneSessionsAsync(db, CancellationToken.None);
            await using var connection2 = new SqliteConnection($"Data Source={path}");
            await connection2.OpenAsync();
            await using var command2 = new SqliteCommand("SELECT COUNT(*) FROM pragma_table_info('SceneSessions');", connection2);
            Assert.True(Convert.ToInt32(await command2.ExecuteScalarAsync()) >= 12);
        }
        finally { Delete(path); }
    }

    private static string NewPath() => Path.Combine(Path.GetTempPath(), $"chatapp-scene-{Guid.NewGuid():N}.db");
    private static void Delete(string path)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" }) if (File.Exists(path + suffix)) File.Delete(path + suffix);
    }
    private sealed class Factory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={path}").Options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class ZeroEmbeddingService : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 0.5f, 0.5f });

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.5f, 0.5f }).ToArray());
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) =>
            Task.FromResult(!string.IsNullOrWhiteSpace(settings.ApiKey));
    }

    private sealed class RecordingGroupChatService(IChatHistoryService history) : IGroupChatService
    {
        public int CallCount { get; private set; }

        public async Task<GroupChatTurnResult> SendAsync(
            int conversationId,
            string userText,
            IProgress<GroupChatEvent>? progress = null,
            CancellationToken ct = default,
            IReadOnlyList<int>? mentionedRoleIds = null,
            bool persistUserMessage = true,
            Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
            Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null)
        {
            CallCount++;
            var members = await history.GetMembersAsync(conversationId, ct);
            var message = await history.AddMessageAsync(new Message
            {
                ConversationId = conversationId,
                RoleId = members[^1].RoleId,
                Author = MessageAuthor.Assistant,
                Content = "可露希尔已经加入场景。",
                SceneSessionId = (await history.GetConversationAsync(conversationId, ct))?.SceneSessionId
            }, ct);
            return new GroupChatTurnResult([message]);
        }
    }

    private sealed class NoopMemoryService : IMemoryService
    {
        public Task<MemoryReplyContext> PrepareForReplyAsync(
            int conversationId,
            int roleId,
            string query,
            CancellationToken ct = default) =>
            Task.FromResult(new MemoryReplyContext(Array.Empty<VectorSearchHit>(), string.Empty));
        public Task RememberAsync(int sourceRoleId, int? conversationId, string content, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task ProcessConversationAsync(int conversationId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchHit>>(Array.Empty<VectorSearchHit>());
        public Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MemoryEntry>>(Array.Empty<MemoryEntry>());
        public Task UpdateAsync(int memoryId, string content, CancellationToken ct = default) => Task.CompletedTask;
        public Task ForgetAsync(int memoryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
