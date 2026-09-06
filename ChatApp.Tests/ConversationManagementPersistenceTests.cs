using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

/// <summary>
/// Persistence coverage for roadmap 2.x: conversation pinning, rename,
/// message citation column and DeleteMessagesFromAsync truncation.
/// </summary>
public class ConversationManagementPersistenceTests
{
    [Fact]
    public async Task PinnedConversationsSortBeforeUnpinnedOnes()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                await InfrastructureModule.MigrateConversationExtrasAsync(db, CancellationToken.None);
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var older = await history.CreateConversationAsync(1, "older");
            var newer = await history.CreateConversationAsync(1, "newer");
            await Task.Delay(20);
            await history.SetConversationPinnedAsync(older.Id, true);

            var list = await history.GetConversationsAsync();

            Assert.Equal(older.Id, list[0].Id);
            Assert.Equal(newer.Id, list[1].Id);
            Assert.True(list[0].IsPinned);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task RenamePersistsAndIsIdempotentForBlankTitles()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                await InfrastructureModule.MigrateConversationExtrasAsync(db, CancellationToken.None);
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conv = await history.CreateConversationAsync(1, "旧名称");

            await history.RenameConversationAsync(conv.Id, "  新名称  ");
            await history.RenameConversationAsync(conv.Id, "   ");

            var reloaded = await history.GetConversationAsync(conv.Id);
            Assert.Equal("新名称", reloaded!.Title);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task GroupAvatarPersistsAndEmptyAvatarRemainsAvailableForCollageFallback()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                await InfrastructureModule.MigrateConversationExtrasAsync(db, CancellationToken.None);
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var custom = await history.CreateGroupConversationAsync("自定义头像", [1, 2], "data:image/png;base64,AA==");
            var fallback = await history.CreateGroupConversationAsync("成员拼图", [1, 2]);

            Assert.Equal("data:image/png;base64,AA==", (await history.GetConversationAsync(custom.Id))!.Avatar);
            Assert.Equal(string.Empty, (await history.GetConversationAsync(fallback.Id))!.Avatar);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task DeletingGroupConversationRemovesMembersMessagesAttachmentsAndDerivedMemories()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Name = "角色一" }, new Role { Name = "角色二" });
                await db.SaveChangesAsync();
            }

            var vectors = new RecordingDeleteVectorStore();
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance, vectors);
            var group = await history.CreateGroupConversationAsync("待删除群聊", [1, 2]);
            await history.AddMessageAsync(new Message
            {
                ConversationId = group.Id,
                RoleId = 1,
                Author = MessageAuthor.Assistant,
                Content = "群聊消息",
                Attachments = [new MessageAttachment { FileName = "快照.png" }]
            });
            await using (var db = await factory.CreateDbContextAsync())
            {
                db.MemoryEntries.Add(new MemoryEntry
                {
                    RoleId = 1,
                    ConversationId = group.Id,
                    Content = "群聊记忆",
                    ExternalId = "mem:group-delete"
                });
                await db.SaveChangesAsync();
            }

            await history.DeleteConversationAsync(group.Id);
            await history.DeleteConversationAsync(group.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() => history.AddMessageAsync(new Message
            {
                ConversationId = group.Id,
                RoleId = 1,
                Author = MessageAuthor.Assistant,
                Content = "迟到回复"
            }));

            await using var verify = await factory.CreateDbContextAsync();
            Assert.Null(await verify.Conversations.FindAsync(group.Id));
            Assert.Empty(await verify.ConversationMembers.Where(member => member.ConversationId == group.Id).ToListAsync());
            Assert.Empty(await verify.Messages.Where(message => message.ConversationId == group.Id).ToListAsync());
            Assert.Empty(await verify.MessageAttachments.ToListAsync());
            Assert.Empty(await verify.MemoryEntries.Where(memory => memory.ConversationId == group.Id).ToListAsync());
            Assert.Equal(2, await verify.Roles.CountAsync());
            Assert.Equal(new[] { "mem:group-delete" }, vectors.DeletedIds);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task DeleteMessagesFromAsyncRemovesTailAndKeepsEarlierMessages()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                await InfrastructureModule.MigrateConversationExtrasAsync(db, CancellationToken.None);
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conv = await history.CreateConversationAsync(1, "对话");
            var m1 = await history.AddMessageAsync(new Message { ConversationId = conv.Id, RoleId = 1, Author = MessageAuthor.User, Content = "1" });
            var m2 = await history.AddMessageAsync(new Message { ConversationId = conv.Id, RoleId = 1, Author = MessageAuthor.Assistant, Content = "2" });
            var m3 = await history.AddMessageAsync(new Message { ConversationId = conv.Id, RoleId = 1, Author = MessageAuthor.User, Content = "3" });

            var removed = await history.DeleteMessagesFromAsync(conv.Id, m2.Id);

            Assert.Equal(2, removed);
            var remaining = await history.GetMessagesAsync(conv.Id);
            Assert.Single(remaining);
            Assert.Equal(m1.Id, remaining[0].Id);
            // Idempotent: nothing left to remove from m2's id onward.
            Assert.Equal(0, await history.DeleteMessagesFromAsync(conv.Id, m2.Id));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task AssistantMetadataRoundTripsThroughTheDatabase()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                await InfrastructureModule.MigrateConversationExtrasAsync(db, CancellationToken.None);
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conv = await history.CreateConversationAsync(1, "对话");
            var saved = await history.AddMessageAsync(new Message
            {
                ConversationId = conv.Id,
                RoleId = 1,
                Author = MessageAuthor.Assistant,
                Content = "grounded reply",
                CitedDocumentIds = "3,7",
                SuggestedReplies = "先检查\n问清楚"
            });

            var reloaded = await history.GetMessagesAsync(conv.Id);

            Assert.Equal("3,7", reloaded[0].CitedDocumentIds);
            Assert.Equal(new[] { 3, 7 }, reloaded[0].GetCitedDocumentIdList());
            Assert.Equal(new[] { "先检查", "问清楚" }, reloaded[0].GetSuggestedReplyList());
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task CitationMigrationIsIdempotentOnOldDatabases()
    {
        var path = NewDatabasePath();
        try
        {
            // Simulate a pre-2.x database without IsPinned / CitedDocumentIds.
            await using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                await connection.OpenAsync();
                await using var createMessages = new SqliteCommand(
                    "CREATE TABLE \"Messages\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, " +
                    "\"ConversationId\" INTEGER NOT NULL, \"RoleId\" INTEGER NOT NULL, " +
                    "\"Author\" INTEGER NOT NULL, \"Content\" TEXT NOT NULL, " +
                    "\"TokenEstimate\" INTEGER NOT NULL, \"CreatedAt\" TEXT NOT NULL);", connection);
                await createMessages.ExecuteNonQueryAsync();
                await using var createConversations = new SqliteCommand(
                    "CREATE TABLE \"Conversations\" (\"Id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, " +
                    "\"RoleId\" INTEGER NULL, \"Type\" INTEGER NOT NULL DEFAULT 0, " +
                    "\"Title\" TEXT NOT NULL DEFAULT '', " +
                    "\"CreatedAt\" TEXT NOT NULL, \"UpdatedAt\" TEXT NOT NULL);", connection);
                await createConversations.ExecuteNonQueryAsync();
            }

            var factory = new TestDbContextFactory(path);
            for (var i = 0; i < 2; i++)
            {
                await using var db = await factory.CreateDbContextAsync();
                await InfrastructureModule.MigrateConversationExtrasAsync(db, CancellationToken.None);
            }

            await using var verify = new SqliteConnection($"Data Source={path}");
            await verify.OpenAsync();
            await using var checkConv = new SqliteCommand(
                "SELECT count(*) FROM pragma_table_info('Conversations') WHERE name='IsPinned';", verify);
            await using var checkAvatar = new SqliteCommand(
                "SELECT count(*) FROM pragma_table_info('Conversations') WHERE name='Avatar';", verify);
            await using var checkMsg = new SqliteCommand(
                "SELECT count(*) FROM pragma_table_info('Messages') WHERE name='CitedDocumentIds';", verify);
            await using var checkSuggestions = new SqliteCommand(
                "SELECT count(*) FROM pragma_table_info('Messages') WHERE name='SuggestedReplies';", verify);
            Assert.Equal(1L, (long)(await checkConv.ExecuteScalarAsync())!);
            Assert.Equal(1L, (long)(await checkAvatar.ExecuteScalarAsync())!);
            Assert.Equal(1L, (long)(await checkMsg.ExecuteScalarAsync())!);
            Assert.Equal(1L, (long)(await checkSuggestions.ExecuteScalarAsync())!);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task MemoryUpdateRewritesContentAndReEmbedsVector()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                await InfrastructureModule.MigrateConversationExtrasAsync(db, CancellationToken.None);
            }

            var embedding = new RecordingEmbeddingService();
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={path};Pooling=False");
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var config = new FixedConfigurationService(new AiSettings());
            var memory = new MemoryService(factory, embedding, vectors, history, config,
                NullLogger<MemoryService>.Instance);

            var entry = new MemoryEntry { RoleId = 1, Content = "旧记忆", ExternalId = "mem:1:a" };
            await using (var db = await factory.CreateDbContextAsync())
            {
                db.MemoryEntries.Add(entry);
                await db.SaveChangesAsync();
            }
            await vectors.UpsertAsync(new VectorRecord
            {
                Id = "mem:1:a",
                Scope = "memory:1",
                Content = "旧记忆",
                Embedding = new[] { 1f, 0f }
            });

            await memory.UpdateAsync(entry.Id, " 新记忆 ");

            var list = await memory.ListAllAsync();
            Assert.Single(list);
            Assert.Equal("新记忆", list[0].Content);
            Assert.Equal("mem:1:a", list[0].ExternalId);
            // The vector was re-embedded under the same key with the new content.
            Assert.Equal(1, embedding.CallCount);
            Assert.Contains("新记忆", embedding.EmbeddedTexts);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task SharedMemoryRecallIncludesMemoriesFromEverySourceRole()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Name = "阿澄" }, new Role { Name = "林溪" });
                await db.SaveChangesAsync();
            }

            var embedding = new RecordingEmbeddingService();
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={path};Pooling=False");
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var memory = new MemoryService(
                factory,
                embedding,
                vectors,
                history,
                new FixedConfigurationService(new AiSettings { MemoryTopK = 5 }),
                NullLogger<MemoryService>.Instance);

            await memory.RememberAsync(1, null, "阿澄触发的事件");
            await memory.RememberAsync(2, null, "林溪触发的事件");

            var hits = await memory.RecallSharedAsync("共同经历");

            Assert.Equal(2, hits.Count);
            Assert.Contains(hits, hit => hit.Record.Metadata["sourceRoleName"] == "阿澄");
            Assert.Contains(hits, hit => hit.Record.Metadata["sourceRoleName"] == "林溪");
            Assert.Equal(2, (await memory.ListAllAsync()).Count);

            var forgotten = (await memory.ListAllAsync()).Single(entry => entry.RoleId == 1);
            await memory.ForgetAsync(forgotten.Id);
            Assert.DoesNotContain(await memory.ListAllAsync(), entry => entry.Id == forgotten.Id);
            Assert.DoesNotContain(await memory.RecallSharedAsync("共同经历"),
                hit => hit.Record.Id == forgotten.ExternalId);

            await memory.ClearAllAsync();
            Assert.Empty(await memory.ListAllAsync());
            Assert.Empty(await memory.RecallSharedAsync("共同经历"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task GroupConversationExtractsSharedMemoriesWithEachSpeakerAsSource()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Name = "角色一" }, new Role { Name = "角色二" });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateGroupConversationAsync("共享事件", [1, 2]);
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 0,
                Author = MessageAuthor.User,
                Content = "大家记住今天的约定"
            });
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.Assistant,
                Content = "角色一答应了"
            });
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 2,
                Author = MessageAuthor.Assistant,
                Content = "角色二也答应了"
            });

            var memory = new MemoryService(
                factory,
                new RecordingEmbeddingService(),
                new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False"),
                history,
                new FixedConfigurationService(new AiSettings { MemoryBatchSize = 3 }),
                NullLogger<MemoryService>.Instance);

            await memory.ProcessConversationAsync(conversation.Id);

            var entries = await memory.ListAllAsync();
            Assert.Equal(2, entries.Count);
            Assert.Equal(new[] { 1, 2 }, entries.Select(entry => entry.RoleId).OrderBy(id => id));
            Assert.All(entries, entry => Assert.Equal(conversation.Id, entry.ConversationId));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task MemoryExtractionProcessesEveryCompleteBatchAndStoresOnlyConciseSummaries()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Name = "凯尔希" });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "连续剧情");
            foreach (var (author, content) in new[]
                     {
                         (MessageAuthor.User, "博士带着异常报告来到医疗部。"),
                         (MessageAuthor.Assistant, "凯尔希确认报告异常，安排第一次检查。"),
                         (MessageAuthor.User, "检查结束后，博士询问下午会议安排。"),
                         (MessageAuthor.Assistant, "凯尔希要求先吃午饭，再去会议室。"),
                         (MessageAuthor.User, "午饭后两人抵达会议室核对文件。"),
                         (MessageAuthor.Assistant, "文件核对完成，下一步等待技术部结果。")
                     })
            {
                await history.AddMessageAsync(new Message
                {
                    ConversationId = conversation.Id,
                    RoleId = 1,
                    Author = author,
                    Content = content
                });
            }

            var memory = new MemoryService(
                factory,
                new RecordingEmbeddingService(),
                new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False"),
                history,
                new FixedConfigurationService(new AiSettings { MemoryBatchSize = 2, MemoryTopK = 10 }),
                NullLogger<MemoryService>.Instance);

            await memory.ProcessConversationAsync(conversation.Id);
            await memory.ProcessConversationAsync(conversation.Id);

            var entries = await memory.ListAllAsync();
            Assert.Equal(3, entries.Count);
            Assert.All(entries, entry =>
            {
                Assert.InRange(entry.Content.Length, 1, 50);
                Assert.DoesNotContain('\n', entry.Content);
                Assert.DoesNotContain("用户：", entry.Content);
                Assert.DoesNotContain("AI：", entry.Content);
            });
            Assert.Equal(3, (await memory.RecallSharedAsync("医疗部会议文件")).Count);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task ReplyPreparationSummarizesCompleteBatchesThenReturnsOnlyPendingContext()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Name = "凯尔希" });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "回复前记忆准备");
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "第一条等待总结的用户消息"
            });
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.Assistant,
                Content = "第二条等待总结的角色回复"
            });
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "第三条尚未总结的当前问题"
            });

            var memory = new MemoryService(
                factory,
                new RecordingEmbeddingService(),
                new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False"),
                history,
                new FixedConfigurationService(new AiSettings
                {
                    EnableLongTermMemory = true,
                    MemoryBatchSize = 2,
                    MemoryTopK = 5
                }),
                NullLogger<MemoryService>.Instance);

            var replyContext = await memory.PrepareForReplyAsync(
                conversation.Id,
                1,
                "当前问题");

            Assert.Single(replyContext.LongTermMemories);
            Assert.Contains("第三条尚未总结的当前问题", replyContext.UnsummarizedContext);
            Assert.DoesNotContain("第一条等待总结的用户消息", replyContext.UnsummarizedContext);
            Assert.DoesNotContain("第二条等待总结的角色回复", replyContext.UnsummarizedContext);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task GroupReplyPreparationIncludesOnlyUserAndCurrentRolePendingMessages()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Name = "阿米娅" }, new Role { Name = "凯尔希" });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateGroupConversationAsync("角色隔离", [1, 2]);
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 0,
                Author = MessageAuthor.User,
                Content = "用户提出行动问题"
            });
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.Assistant,
                Content = "阿米娅尚未总结的答复"
            });
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 2,
                Author = MessageAuthor.Assistant,
                Content = "凯尔希尚未总结的答复"
            });

            var memory = new MemoryService(
                factory,
                new RecordingEmbeddingService(),
                new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False"),
                history,
                new FixedConfigurationService(new AiSettings { EnableLongTermMemory = false }),
                NullLogger<MemoryService>.Instance);

            var amiyaContext = await memory.PrepareForReplyAsync(conversation.Id, 1, "行动问题");
            var kaltsitContext = await memory.PrepareForReplyAsync(conversation.Id, 2, "行动问题");

            Assert.Contains("用户提出行动问题", amiyaContext.UnsummarizedContext);
            Assert.Contains("阿米娅尚未总结的答复", amiyaContext.UnsummarizedContext);
            Assert.DoesNotContain("凯尔希尚未总结的答复", amiyaContext.UnsummarizedContext);
            Assert.Contains("用户提出行动问题", kaltsitContext.UnsummarizedContext);
            Assert.Contains("凯尔希尚未总结的答复", kaltsitContext.UnsummarizedContext);
            Assert.DoesNotContain("阿米娅尚未总结的答复", kaltsitContext.UnsummarizedContext);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task ReplyPreparationKeepsPendingContextWhenMemoryProvidersFail()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Name = "凯尔希" });
                await db.SaveChangesAsync();
            }

            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "记忆服务失败回退");
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.User,
                Content = "即使向量服务失败也必须保留的问题"
            });
            await history.AddMessageAsync(new Message
            {
                ConversationId = conversation.Id,
                RoleId = 1,
                Author = MessageAuthor.Assistant,
                Content = "这一条也尚未成功总结"
            });

            var memory = new MemoryService(
                factory,
                new ThrowingEmbeddingService(),
                new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance, $"Data Source={path};Pooling=False"),
                history,
                new FixedConfigurationService(new AiSettings
                {
                    EnableLongTermMemory = true,
                    MemoryBatchSize = 2
                }),
                NullLogger<MemoryService>.Instance);

            var replyContext = await memory.PrepareForReplyAsync(conversation.Id, 1, "当前问题");

            Assert.Empty(replyContext.LongTermMemories);
            Assert.Contains("即使向量服务失败也必须保留的问题", replyContext.UnsummarizedContext);
            Assert.Contains("这一条也尚未成功总结", replyContext.UnsummarizedContext);
            await using var verify = await factory.CreateDbContextAsync();
            Assert.False(await verify.Settings.AnyAsync(setting => setting.Key == $"memconv:{conversation.Id}"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task ExistingOversizedAutomaticMemoryIsCompressedBeforeNextRecall()
    {
        var path = NewDatabasePath();
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Name = "凯尔希" });
                db.Conversations.Add(new Conversation
                {
                    Id = 1,
                    RoleId = 1,
                    Type = ConversationType.Private,
                    Title = "凯尔希私聊"
                });
                db.MemoryEntries.Add(new MemoryEntry
                {
                    RoleId = 1,
                    ConversationId = 1,
                    ExternalId = "mem:1:1:legacy:0",
                    Content = string.Concat(Enumerable.Repeat("用户与凯尔希反复核对体检报告和会议文件。", 8))
                });
                await db.SaveChangesAsync();
            }

            var embedding = new RecordingEmbeddingService();
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={path};Pooling=False");
            await vectors.UpsertAsync(new VectorRecord
            {
                Id = "mem:1:1:legacy:0",
                Scope = "memory:shared",
                Content = "旧的超长记忆",
                Embedding = new[] { 0.5f, 0.5f }
            });
            var memory = new MemoryService(
                factory,
                embedding,
                vectors,
                new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance),
                new FixedConfigurationService(new AiSettings { MemoryBatchSize = 50 }),
                NullLogger<MemoryService>.Instance);

            await memory.ProcessConversationAsync(1);

            var entry = Assert.Single(await memory.ListAllAsync());
            Assert.InRange(entry.Content.Length, 1, 50);
            Assert.DoesNotContain('\n', entry.Content);
            Assert.Contains(entry.Content, embedding.EmbeddedTexts);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private sealed class RecordingEmbeddingService : IEmbeddingService
    {
        public int CallCount { get; private set; }
        public List<string> EmbeddedTexts { get; } = new();

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
        {
            CallCount++;
            EmbeddedTexts.Add(text);
            return Task.FromResult(new[] { 0.5f, 0.5f });
        }

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
        {
            CallCount++;
            EmbeddedTexts.AddRange(texts);
            return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.5f, 0.5f }).ToArray());
        }
    }

    private sealed class ThrowingEmbeddingService : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            throw new InvalidOperationException("测试用 Embedding 失败");

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("测试用 Embedding 失败");
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class RecordingDeleteVectorStore : IVectorStore
    {
        public List<string> DeletedIds { get; } = new();

        public Task UpsertAsync(VectorRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpsertBatchAsync(IEnumerable<VectorRecord> records, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
            float[] queryVector,
            string scope,
            int topK,
            double minScore = 0,
            IReadOnlySet<string>? allowedIds = null,
            string? requiredProfile = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchHit>>(Array.Empty<VectorSearchHit>());

        public Task DeleteAsync(string id, CancellationToken ct = default)
        {
            DeletedIds.Add(id);
            return Task.CompletedTask;
        }

        public Task DeleteByScopeAsync(string scope, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"chatapp-tests-{Guid.NewGuid():N}.db");

    private static void DeleteDatabase(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestDbContextFactory(string path)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path}")
                .Options;
        }

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
