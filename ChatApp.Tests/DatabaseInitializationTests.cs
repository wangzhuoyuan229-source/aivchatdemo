using ChatApp.Core.Models;
using ChatApp.Infrastructure;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;

namespace ChatApp.Tests;

public sealed class DatabaseInitializationTests
{
    [Theory]
    [InlineData("Roles")]
    [InlineData("Conversations")]
    [InlineData("Messages")]
    [InlineData("KnowledgeDocuments")]
    [InlineData("UnknownUserTable")]
    [InlineData("sqlitexUserTable")]
    public async Task RecoveryNeverCompletesOrReplacesAStoreWithAnyDomainOrUnknownTable(string table)
    {
        var directory = Path.Combine(Path.GetTempPath(), "chatapp-initialize-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={Path.Combine(directory, "test.db")};Pooling=False").Options;
            await using var db = new AppDbContext(options);
            var quotedTable = "\"" + table.Replace("\"", "\"\"") + "\"";
            var createSql = $"CREATE TABLE {quotedTable} (Value TEXT NOT NULL);";
            var insertSql = $"INSERT INTO {quotedTable} VALUES ('existing-user-data');";
            var selectSql = $"SELECT Value FROM {quotedTable}";
            await db.Database.ExecuteSqlRawAsync(createSql);
            await db.Database.ExecuteSqlRawAsync(insertSql);

            await InfrastructureModule.EnsureApplicationSchemaAsync(db, CancellationToken.None);
            await InfrastructureModule.EnsureApplicationSchemaAsync(db, CancellationToken.None);

            Assert.Equal(table, Assert.Single(await db.Database.SqlQueryRaw<string>(
                "SELECT name AS Value FROM sqlite_master WHERE type='table'").ToListAsync()));
            Assert.Equal("existing-user-data", Assert.Single(await db.Database.SqlQueryRaw<string>(selectSql).ToListAsync()));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task StartupCreatesTheFullSchemaAndPreservesAuxiliaryDataAcrossRepeatedInitialization(
        bool vectorStoreOpenedFirst, bool interruptedKnowledgeMigration, bool interruptedGroupMigration)
    {
        var directory = Path.Combine(Path.GetTempPath(), "chatapp-initialize-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var connectionString = $"Data Source={Path.Combine(directory, "test.db")};Pooling=False";
        using var services = new ServiceCollection()
            .AddDbContextFactory<AppDbContext>(options => options.UseSqlite(connectionString))
            .BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            if (vectorStoreOpenedFirst)
            {
                var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, connectionString);
                await vectors.UpsertAsync(new VectorRecord
                {
                    Id = "saved-vector", Scope = "knowledge", Content = "保留的辅助资料",
                    Embedding = [0.25f, 0.75f], Metadata = new Dictionary<string, string> { ["document"] = "saved" }
                });
            }
            if (interruptedKnowledgeMigration)
            {
                await using var db = await factory.CreateDbContextAsync();
                // Replay the old startup's first failure instead of inventing a
                // partial schema: this creates KnowledgeGroups, then fails.
                Task RunLegacyMigrationAsync(string method) => (Task)typeof(InfrastructureModule)
                    .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!
                    .Invoke(null, [db, CancellationToken.None])!;
                await Assert.ThrowsAsync<SqliteException>(() => RunLegacyMigrationAsync("MigrateKnowledgeGroupsAsync"));
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "KnowledgeGroups" VALUES (7, '已有辅助分组', '2026-09-30 00:00:00');
                    """);
                if (interruptedGroupMigration)
                {
                    // A second old startup skips the existing knowledge group
                    // table and creates ConversationMembers before failing.
                    await RunLegacyMigrationAsync("MigrateKnowledgeGroupsAsync");
                    await Assert.ThrowsAsync<SqliteException>(() => RunLegacyMigrationAsync("MigrateGroupChatAsync"));
                    await db.Database.ExecuteSqlRawAsync("""
                        INSERT INTO "ConversationMembers" ("Id", "ConversationId", "RoleId", "JoinedAt", "DisplayOrder")
                        VALUES (8, 99, 88, '2026-09-30 00:00:00', 7);
                        """);
                }
            }

            await InfrastructureModule.InitializeAsync(services);
            await using (var db = await factory.CreateDbContextAsync())
            {
                var role = new Role { Name = "初始化后创建的角色" };
                db.Roles.Add(role);
                await db.SaveChangesAsync();
                var conversation = new Conversation { RoleId = role.Id, Title = "保留的对话" };
                db.Conversations.Add(conversation);
                await db.SaveChangesAsync();
                db.Messages.Add(new Message { ConversationId = conversation.Id, RoleId = role.Id,
                    Author = MessageAuthor.User, Content = "保留的用户消息" });
                db.KnowledgeDocuments.Add(new KnowledgeDocument { Title = "初始化后创建的资料" });
                await db.SaveChangesAsync();
            }
            await InfrastructureModule.InitializeAsync(services);

            await using (var db = await factory.CreateDbContextAsync())
            {
                var tables = await db.Database.SqlQueryRaw<string>(
                    "SELECT name AS Value FROM sqlite_master WHERE type='table'").ToListAsync();
                Assert.All(db.Model.GetEntityTypes(), entity => Assert.Contains(entity.GetTableName(), tables));
                Assert.Equal("初始化后创建的角色", (await db.Roles.SingleAsync()).Name);
                Assert.Equal("保留的对话", (await db.Conversations.SingleAsync()).Title);
                Assert.Equal("保留的用户消息", (await db.Messages.SingleAsync()).Content);
                Assert.Equal("初始化后创建的资料", (await db.KnowledgeDocuments.SingleAsync()).Title);
                if (vectorStoreOpenedFirst)
                {
                    var saved = await db.Database.SqlQueryRaw<string>(
                        "SELECT Content AS Value FROM Vectors WHERE Id='saved-vector'").ToListAsync();
                    Assert.Equal("保留的辅助资料", Assert.Single(saved));
                    Assert.Equal("0000803E0000403F", Assert.Single(await db.Database.SqlQueryRaw<string>(
                        "SELECT hex(Embedding) AS Value FROM Vectors WHERE Id='saved-vector'").ToListAsync()));
                    Assert.Equal("{\"document\":\"saved\"}", Assert.Single(await db.Database.SqlQueryRaw<string>(
                        "SELECT Metadata AS Value FROM Vectors WHERE Id='saved-vector'").ToListAsync()));
                }
                Assert.Equal(interruptedKnowledgeMigration ? 1 : 0, await db.KnowledgeGroups.CountAsync());
                if (interruptedKnowledgeMigration)
                    Assert.Equal("已有辅助分组", (await db.KnowledgeGroups.SingleAsync(group => group.Id == 7)).Name);
                if (interruptedGroupMigration)
                {
                    var member = await db.ConversationMembers.SingleAsync();
                    Assert.Equal(8, member.Id);
                    Assert.Equal(99, member.ConversationId);
                    Assert.Equal(88, member.RoleId);
                    Assert.Equal(7, member.DisplayOrder);
                }
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
