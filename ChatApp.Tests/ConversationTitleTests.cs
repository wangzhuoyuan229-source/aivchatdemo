using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;
using ChatApp.Infrastructure.Lightweight;
using Microsoft.Data.Sqlite;
using Xunit;

namespace ChatApp.Tests;

public sealed class ConversationTitleTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private string DatabasePath => Path.Combine(directory, "chatapp-lite.db");
    private ConversationStore Open() => new(DatabasePath);

    [Fact]
    public void Fresh_store_has_the_title_schema()
    {
        Open();
        Assert.Equal(6L, Sql("PRAGMA user_version"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Upgrade_keeps_old_names_and_messages_without_guessing_creation_time(int previousVersion)
    {
        var store = Open();
        var old = store.CreateConversation();
        store.AppendTurn(old.Id, 0, "打开仓库", "仓库门开了");
        Sql("ALTER TABLE Conversations DROP COLUMN ForgottenThrough; PRAGMA user_version = 5;");
        if (previousVersion <= 4)
            Sql("ALTER TABLE MemoryEntries DROP COLUMN Locked; ALTER TABLE MemoryEntries DROP COLUMN Manual; PRAGMA user_version = 4;");
        if (previousVersion <= 3)
            Sql("ALTER TABLE MemoryEntries DROP COLUMN EvidenceVersion; PRAGMA user_version = 3;");
        if (previousVersion <= 2)
        {
            Sql("""
                DROP TABLE ConversationTitleJobs;
                ALTER TABLE Conversations DROP COLUMN CreatedAt;
                ALTER TABLE Conversations DROP COLUMN TitleState;
                PRAGMA user_version = 2;
                """);
        }
        if (previousVersion == 1)
        {
            Sql("""
                DROP TABLE ReplyVersions;
                ALTER TABLE Messages DROP COLUMN Archived;
                ALTER TABLE Messages DROP COLUMN Pending;
                ALTER TABLE Messages DROP COLUMN Continuation;
                ALTER TABLE Messages DROP COLUMN GenerationInput;
                ALTER TABLE Messages DROP COLUMN SelectedVersion;
                PRAGMA user_version = 1;
                """);
        }

        store = Open();
        var migrated = Assert.Single(store.ListConversations());
        Assert.Equal(old.Title, migrated.Title);
        if (previousVersion <= 2)
        {
            Assert.Null(migrated.CreatedAt);
            Assert.Equal(ConversationTitleState.Legacy, migrated.TitleState);
        }
        else
        {
            Assert.Equal(old.CreatedAt, migrated.CreatedAt);
            Assert.Equal(old.TitleState, migrated.TitleState);
        }
        Assert.Equal("仓库门开了", store.ReadMessages(old.Id)[1].Content);
        if (previousVersion <= 2)
            Assert.Empty(store.ListPendingTitles());
        else
            Assert.Equal([old.Id], store.ListPendingTitles());
        Assert.Equal(migrated, Open().GetConversation(old.Id));
        var backup = Assert.Single(Directory.GetFiles(directory, "*.bak"));
        Assert.Equal((long)previousVersion, Sql("PRAGMA user_version", backup));
    }

    [Fact]
    public async Task Saved_title_is_unique_fixed_and_does_not_reorder_the_list()
    {
        var store = Open();
        var archived = store.CreateConversation("雨夜的码头");
        store.Hide(archived);
        var item = store.CreateConversation();
        Assert.Matches(@"^\d{12}(-\d+)?$", item.Title);
        Assert.NotNull(item.CreatedAt);
        var first = store.CommitTurn(item.Id, 0, null, "来到码头", "潮水拍着栈桥", false, [], [], pending: true);
        var model = new HeldModel();
        var titles = new ConversationTitleService(store);
        var titleTask = titles.GenerateAsync(item.Id, model);
        var prompt = await model.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ChatSpeaker.User, prompt[1].Speaker);
        Assert.Equal("用户发言\n来到码头\n\n故事正文\n潮水拍着栈桥", prompt[1].Content);
        store.AppendTurn(item.Id, first, "继续", "小艇靠岸");
        var newer = store.CreateConversation("后建的记录");
        Sql($"UPDATE Conversations SET UpdatedAt = UpdatedAt + 1000 WHERE Id = {newer}");
        var order = store.ListConversations().Select(c => c.Id).ToArray();
        var snapshot = store.GetConversation(item.Id)!;
        model.Response.SetResult("「雨夜的码头」");

        Assert.True(await titleTask);
        var renamed = Open().GetConversation(item.Id)!;
        Assert.Equal("雨夜的码头-2", renamed.Title);
        Assert.Equal(ConversationTitleState.Automatic, renamed.TitleState);
        Assert.Equal(snapshot.CreatedAt, renamed.CreatedAt);
        Assert.Equal(snapshot.Revision, renamed.Revision);
        Assert.Equal(order, store.ListConversations().Select(c => c.Id));
        Assert.False(await titles.GenerateAsync(item.Id, model));
        Assert.Equal(1, model.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_title_cannot_replace_a_manual_name_or_write_into_archive(bool archive)
    {
        var store = Open();
        var item = store.CreateConversation();
        store.AppendTurn(item.Id, 0, "来到码头", "小艇靠岸");
        var held = new HeldModel();
        var task = new ConversationTitleService(store).GenerateAsync(item.Id, held);
        await held.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));

        if (archive)
            store.Hide(item.Id);
        else
            store.Rename(item.Id, item.Title);

        held.Response.SetResult("雨夜的码头");
        Assert.False(await task);
        Assert.Equal(item.Title, Assert.Single(store.ListConversations(archived: archive)).Title);
        Assert.Empty(store.ListPendingTitles());
        if (!archive)
            Assert.Equal(ConversationTitleState.Manual, store.GetConversation(item.Id)!.TitleState);
    }

    [Fact]
    public async Task Switching_A_to_B_to_A_creates_a_new_generation_and_rejects_the_old_A()
    {
        var store = Open();
        var item = store.CreateConversation();
        var end = store.CommitTurn(item.Id, 0, null, "来到码头", "潮水拍着栈桥", false, [], [], pending: true);
        var titles = new ConversationTitleService(store);
        var oldA = new HeldModel();
        var oldTask = titles.GenerateAsync(item.Id, oldA);
        await oldA.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        store.AddReplyVersion(item.Id, end, store.GetConversation(item.Id)!.Revision, "小艇被海浪颠起来", [], []);
        var modelB = new HeldModel();
        var taskB = titles.GenerateAsync(item.Id, modelB);
        Assert.Contains("小艇被海浪颠起来", (await modelB.Called.Task.WaitAsync(TimeSpan.FromSeconds(5)))[1].Content);
        store.SelectReplyVersion(item.Id, end, 0);
        var modelA = new HeldModel();
        var taskA = titles.GenerateAsync(item.Id, modelA);
        Assert.Contains("潮水拍着栈桥", (await modelA.Called.Task.WaitAsync(TimeSpan.FromSeconds(5)))[1].Content);

        oldA.Response.SetResult("失效的第一版");
        modelB.Response.SetResult("失效的第二版");
        Assert.False(await oldTask);
        Assert.False(await taskB);
        modelA.Response.SetResult("夜潮拍栈桥");
        Assert.True(await taskA);
        Assert.Equal("夜潮拍栈桥", store.GetConversation(item.Id)!.Title);
    }

    [Fact]
    public async Task Continuation_withdrawal_preserves_the_first_turn_but_first_turn_withdrawal_does_not()
    {
        var store = Open();
        var item = store.CreateConversation();
        var titles = new ConversationTitleService(store);
        var held = new HeldModel();
        Assert.False(await titles.GenerateAsync(item.Id, held));

        var first = store.AppendTurn(item.Id, 0, "来到码头", "小艇靠岸");
        var draft = store.ReadTitleDraft(item.Id);
        Assert.NotNull(draft);
        var next = store.CommitTurn(item.Id, first, null, "继续", "灯光灭了", false, [], [], continuation: true);
        store.WithdrawTurn(item.Id, next);
        Assert.Equal(draft, store.ReadTitleDraft(item.Id));

        var task = titles.GenerateAsync(item.Id, held);
        await held.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        store.WithdrawTurn(item.Id, first);
        Assert.Empty(store.ListPendingTitles());
        held.Response.SetResult("已撤回的正文");
        Assert.False(await task);
        store.AppendTurn(item.Id, 0, "到了郊区", "旧铁轨延伸出去");
        Assert.Equal("到了郊区", store.ReadTitleDraft(item.Id)!.UserText);
    }

    [Fact]
    public async Task Titles_skip_director_commands_web_sources_and_external_memory()
    {
        var store = Open();
        var source = store.CreateConversation("外部资料");
        var sourceReply = store.AppendTurn(source, 0, "船舱编号", "已记录");
        Assert.True(store.SaveMemories(source, 0, sourceReply, [new("船舱编号", ["编号"])]));
        var item = store.CreateConversation();
        store.SetInheritance(item.Id, source, true);
        var memory = Assert.Single(store.ReadMemoryCandidates(item.Id)).Id;
        var first = store.CommitTurn(item.Id, 0, null, "私有幕后指令", "私有外部记忆", true, [memory], []);
        Assert.Null(store.ReadTitleDraft(item.Id));
        store.CommitTurn(item.Id, first, null, "来到码头", "来自网页的资料", false, [],
            [new("资料页", "https://example.org", "网页正文")]);

        var model = new HeldModel();
        var task = new ConversationTitleService(store).GenerateAsync(item.Id, model);
        var prompt = await model.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, prompt.Count);
        Assert.Equal("用户发言\n来到码头", prompt[1].Content);
        model.Response.SetResult("雨夜的码头");
        Assert.True(await task);
    }

    [Fact]
    public async Task The_retry_budget_survives_restart_and_stops_after_the_second_attempt()
    {
        var store = Open();
        var item = store.CreateConversation();
        store.AppendTurn(item.Id, 0, "来到码头", "小艇靠岸");
        Assert.True(store.TryReserveTitleAttempt(store.ReadTitleDraft(item.Id)!));

        store = Open();
        Assert.Equal(item.Id, Assert.Single(store.ListPendingTitles()));
        var fake = new HeldModel();
        var task = new ConversationTitleService(store).GenerateAsync(item.Id, fake);
        await fake.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fake.Response.SetResult("不是标题\n不能保存");
        Assert.False(await task);

        store = Open();
        Assert.Empty(store.ListPendingTitles());
        var current = store.GetConversation(item.Id)!;
        Assert.Equal(ConversationTitleState.Failed, current.TitleState);
        Assert.Equal(item.Title, current.Title);
        Assert.False(await new ConversationTitleService(store).GenerateAsync(item.Id, fake));
        Assert.Equal(1, fake.Calls);
    }

    [Fact]
    public async Task Restart_finalizes_jobs_that_already_spent_both_attempts()
    {
        var store = Open();
        var item = store.CreateConversation();
        store.AppendTurn(item.Id, 0, "来到码头", "小艇靠岸");
        Assert.True(store.TryReserveTitleAttempt(store.ReadTitleDraft(item.Id)!));
        Assert.True(store.TryReserveTitleAttempt(store.ReadTitleDraft(item.Id)!));

        var reopened = Open();
        var model = new HeldModel();
        Assert.False(await new ConversationTitleService(reopened).GenerateAsync(item.Id, model));
        Assert.Equal(0, model.Calls);
        Assert.Empty(reopened.ListPendingTitles());
        Assert.Equal(ConversationTitleState.Failed, reopened.GetConversation(item.Id)!.TitleState);
    }

    [Fact]
    public async Task A_failed_first_send_retries_once_and_can_save_the_title()
    {
        var store = Open();
        var item = store.CreateConversation();
        store.AppendTurn(item.Id, 0, "来到码头", "小艇靠岸");
        var model = new RetryModel();
        Assert.True(await new ConversationTitleService(store).GenerateAsync(item.Id, model));
        Assert.Equal(2, model.Calls);
        Assert.Equal("雨夜的码头", store.GetConversation(item.Id)!.Title);
    }

    private sealed class RetryModel : IChatModel
    {
        public int Calls { get; private set; }
        public Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
        {
            Assert.Equal(ChatPurpose.Title, purpose);
            return ++Calls == 1
                ? Task.FromException<string>(new HttpRequestException())
                : Task.FromResult("雨夜的码头");
        }
    }

    private sealed class HeldModel : IChatModel
    {
        public TaskCompletionSource<IReadOnlyList<ChatMessage>> Called { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }

        public Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
        {
            Assert.Equal(ChatPurpose.Title, purpose);
            Calls++;
            Called.TrySetResult(messages);
            return Response.Task;
        }
    }

    private object? Sql(string sql, string? path = null)
    {
        using var db = new SqliteConnection($"Data Source={path ?? DatabasePath};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
