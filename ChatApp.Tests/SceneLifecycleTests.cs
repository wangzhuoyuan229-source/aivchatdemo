using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
            Assert.Equal("凯尔希+08-23 14:00+会议室", scene.Title);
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
        Assert.True(SceneDirectorService.IsExplicitSceneClosure("（会议结束，其他人都走了，只剩我和凯尔希）"));
        Assert.False(SceneDirectorService.IsExplicitSceneClosure("会议还在继续，我看向凯尔希"));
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
}
