using System.Net;
using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;
using ChatApp.Infrastructure.Lightweight;
using Microsoft.Data.Sqlite;
using Xunit;

namespace ChatApp.Tests;

public sealed class AuthorWorkflowTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(directory, "author.db");
    private ConversationStore Open() => new(DbPath);

    [Fact]
    public async Task Lore_permission_is_bound_to_the_send_and_not_reused_by_edit_or_next_turn()
    {
        var store = Open();
        var id = store.CreateConversation("故事", ConversationMode.Author);
        using var http = new WikiHandler();
        using var search = new MoegirlSearch(http);
        var model = new ScriptedModel();
        var chat = new ChatOrchestrator(store, model, search);
        await chat.SendAsync(id, "私人草稿再写一段");
        await chat.SendAsync(id, "私人草稿查这个人", new TurnOptions(Lore: new("青岚", "山城纪")));
        var first = Assert.Single(http.Requests);
        Assert.Equal("/api.php", first.AbsolutePath);
        Assert.Contains("青岚 山城纪", Uri.UnescapeDataString(first.Query));
        Assert.DoesNotContain("私人草稿", Uri.UnescapeDataString(first.Query));
        Assert.Contains("资料专用词", model.Replies[^1]);
        Assert.DoesNotContain("资料专用词", store.ReadMessages(id)[^1].Sources);
        Assert.All(model.Memories, input => Assert.DoesNotContain("资料专用词", input));

        await chat.EditAsync(id, store.ReadMessages(id)[^1].Id, "改写私有草稿", new TurnOptions());
        await chat.SendAsync(id, "继续");
        Assert.Single(http.Requests);
        Assert.DoesNotContain("资料专用词", model.Replies[^1]);
    }

    [Fact]
    public async Task Withdrawing_correction_restores_prior_fact_and_rejects_late_state()
    {
        var store = Open();
        var id = store.CreateConversation("故事", ConversationMode.Author);
        var previous = store.AppendTurn(id, 0, "约在北港交信", "说定了");
        Assert.True(store.SaveMemories(id, 0, previous, [new("在北港交信", ["交信"], "约定", "地点")]));
        var corrected = store.AppendTurn(id, previous, "改在东门", "改在东门交信");
        Assert.True(store.SaveMemories(id, previous, corrected, [new("在东门交信", ["交信"], "约定", "地点")]));
        var revision = store.GetConversation(id)!.Revision;
        Assert.Equal("在东门交信", Assert.Single(store.ReadRecallCandidates(id)).Text);
        store.WithdrawTurn(id, corrected);
        store = Open();
        Assert.Equal("在北港交信", Assert.Single(store.ReadRecallCandidates(id)).Text);
        Assert.False(store.SaveMemories(id, previous, corrected, [new("已撤回地点", [])], revision));

        var model = new ScriptedModel { FailReply = true };
        var chat = new ChatOrchestrator(store, model);
        await Assert.ThrowsAsync<InvalidOperationException>(() => chat.EditAsync(id, previous, "前往新地点", new TurnOptions()));
        Assert.Equal(previous, store.ReadMessages(id)[^1].Id);
        Assert.Equal("在北港交信", Assert.Single(store.ReadRecallCandidates(id)).Text);
    }

    [Fact]
    public async Task Thirty_author_turns_keep_local_state_and_exclude_revoked_text_after_compression()
    {
        var store = Open();
        var source = store.CreateConversation("外部");
        var id = store.CreateConversation("故事", ConversationMode.Author);
        var end = store.AppendTurn(source, 0, "白桦编号", "已记录");
        Assert.True(store.SaveMemories(source, 0, end, [new("白桦编号 X-347", ["白桦"])]));
        store.SetInheritance(id, source, true);
        await new ChatOrchestrator(store, new ScriptedModel { Reply = "复述白桦编号 X-347" }).SendAsync(id, "白桦编号");
        store.SetInheritance(id, source, false);

        var model = new ScriptedModel { TrackPresence = true };
        var chat = new ChatOrchestrator(Open(), model);
        for (var i = 1; i < 30; i++)
            await chat.SendAsync(id, $"第 {i} 轮：继续写");
        var check = Open();
        Assert.Equal(60, check.ReadMessages(id).Count);
        Assert.Contains("X-347", check.ReadMessages(id)[1].Content);
        Assert.True(check.ReadSummary(id)!.ThroughMessageId >= 8);
        Assert.Contains("守门人仍在场", model.Replies[^1]);
        Assert.All(model.Replies.Concat(model.Memories).Concat(model.Summaries), input => Assert.DoesNotContain("X-347", input));
    }

    [Fact]
    public void Legacy_upgrade_keeps_ids_and_produces_a_restorable_sqlite_backup()
    {
        Directory.CreateDirectory(directory);
        using (var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            connection.Open();
            using var fixture = connection.CreateCommand();
            fixture.CommandText = """
                CREATE TABLE Conversations (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, IsHidden INTEGER NOT NULL DEFAULT 0, UpdatedAt INTEGER NOT NULL);
                CREATE TABLE Messages (Id INTEGER PRIMARY KEY AUTOINCREMENT, ConversationId INTEGER NOT NULL REFERENCES Conversations(Id), IsAssistant INTEGER NOT NULL, Content TEXT NOT NULL);
                CREATE TABLE MemoryEntries (Id INTEGER PRIMARY KEY AUTOINCREMENT, ConversationId INTEGER NOT NULL REFERENCES Conversations(Id), Content TEXT NOT NULL, Keywords TEXT NOT NULL, UNIQUE(ConversationId, Content));
                CREATE TABLE MemoryReferences (TargetConversationId INTEGER NOT NULL REFERENCES Conversations(Id), SourceMemoryEntryId INTEGER NOT NULL REFERENCES MemoryEntries(Id), PRIMARY KEY(TargetConversationId, SourceMemoryEntryId));
                INSERT INTO Conversations VALUES (11, '来源', 0, 0), (22, '目标', 0, 0);
                INSERT INTO Messages VALUES (41, 11, 0, '旧约定'), (42, 11, 1, '已确认');
                INSERT INTO MemoryEntries VALUES (101, 11, '旧约定', '["约定"]');
                INSERT INTO MemoryReferences VALUES (22, 101);
                """;
            fixture.ExecuteNonQuery();
        }

        var store = Open();
        Assert.Equal(ConversationMode.Author, store.GetConversation(11)!.Mode);
        Assert.Equal(new[] { 41, 42 }, store.ReadMessages(11, includeArchive: true).Select(message => message.Id));
        Assert.Empty(store.ReadMessages(11));
        Assert.Empty(store.ReadMemoryCandidates(22));
        Assert.Empty(Open().ListMemoryChoices(22));
        var backup = Assert.Single(Directory.GetFiles(directory, "*.bak"));
        using var read = new SqliteConnection($"Data Source={backup};Mode=ReadOnly;Pooling=False");
        read.Open();
        using var check = read.CreateCommand();
        check.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", check.ExecuteScalar());
        check.CommandText = "SELECT Content FROM Messages WHERE Id = 41";
        Assert.Equal("旧约定", check.ExecuteScalar());
    }

    [Fact]
    public async Task Versions_survive_reopen_and_only_the_selected_reply_continues()
    {
        var store = Open();
        var id = store.CreateConversation("版本");
        var originalModel = new ScriptedModel { Reply = "版本甲：北港" };
        var chat = new ChatOrchestrator(store, originalModel, interactive: true);
        await chat.SendAsync(id, "准备出发");
        var first = store.ReadMessages(id)[^1];
        Assert.True(first.Pending);
        Assert.Equal(0, store.ReadConfirmedTail(id));
        var rewrite = new ScriptedModel { Reply = "版本乙：南门" };
        await new ChatOrchestrator(store, rewrite, interactive: true).RewriteAsync(id, first.Id, "", _ => { }, default);
        Assert.DoesNotContain("北港", Assert.Single(rewrite.Replies));
        store = Open();
        Assert.Equal(2, store.ReadReplyVersions(first.Id).Count);
        store.SelectReplyVersion(id, first.Id, 0);
        var next = new ScriptedModel { Reply = "钥匙到了" };
        chat = new ChatOrchestrator(store, next, interactive: true);
        await chat.ContinueAsync(id, "", _ => { }, default);
        Assert.Contains("北港", Assert.Single(next.Replies));
        Assert.DoesNotContain("南门", next.Replies[0]);
        Assert.Equal(first.Id, store.ReadConfirmedTail(id));
        Assert.Equal(3, store.ReadMessages(id).Count);

        await chat.ContinueAsync(id, "", _ => { }, default);
        var last = store.ReadMessages(id)[^1];
        chat.Withdraw(id, last.Id);
        Assert.Equal(3, Open().ReadMessages(id).Count);
        Assert.True(Open().ReadMessages(id)[^1].Pending);
        Assert.Equal(first.Id, store.ReadConfirmedTail(id));
    }

    [Fact]
    public async Task Failed_stream_never_confirms_the_previous_choice_or_saves_a_partial_turn()
    {
        var store = Open();
        var id = store.CreateConversation("断流");
        await new ChatOrchestrator(store, new ScriptedModel(), interactive: true).SendAsync(id, "开始");
        var first = store.ReadMessages(id)[^1];
        var chat = new ChatOrchestrator(store, new BrokenStream(), interactive: true);
        var chunks = new List<string>();
        await Assert.ThrowsAsync<HttpRequestException>(() => chat.ContinueAsync(id, "", chunks.Add, default));
        Assert.Equal("半段预览", Assert.Single(chunks));
        Assert.Equal(first, Open().ReadMessages(id)[^1]);
        Assert.Equal(0, store.ReadConfirmedTail(id));
    }

    [Fact]
    public async Task Rewriting_directed_continuation_preserves_its_direction_and_does_not_add_user_text()
    {
        var store = Open();
        var id = store.CreateConversation("幕后要求");
        var model = new ScriptedModel();
        var chat = new ChatOrchestrator(store, model, interactive: true);
        await chat.SendAsync(id, "值班开始");
        await chat.ContinueAsync(id, "让信使交接夜班", _ => { }, default);
        var last = store.ReadMessages(id)[^1];
        await chat.RewriteAsync(id, last.Id, "", _ => { }, default);
        Assert.Contains("让信使交接夜班", model.Replies[^1]);
        Assert.DoesNotContain(store.ReadMessages(id), row => row.Content.Contains("让信使交接夜班"));
    }

    [Fact]
    public void Revoked_version_does_not_block_other_versions_or_late_extraction()
    {
        var store = Open();
        var source = store.CreateConversation("来源");
        var end = store.AppendTurn(source, 0, "钥匙", "钥匙在北港");
        Assert.True(store.SaveMemories(source, 0, end, [new("钥匙在北港", ["钥匙"])]));
        var memory = Assert.Single(store.ReadMemoryCandidates(source)).Id;
        var target = store.CreateConversation("剧情");
        store.SetInheritance(target, source, true);
        var first = store.CommitTurn(target, 0, null, "开始", "相同文字", false, [], [], pending: true);
        var continuation = store.CommitTurn(target, first, null, "", "推进", false, [], [], continuation: true, pending: true);
        var before = store.ReadMessages(target, throughId: first);
        store.WithdrawTurn(target, continuation);
        store.AddReplyVersion(target, first, store.GetConversation(target)!.Revision, "相同文字", [memory], []);
        store.AddReplyVersion(target, first, store.GetConversation(target)!.Revision, "第三版", [], []);
        store.SetInheritance(target, source, false);
        Assert.Equal(new[] { 0, 2 }, store.ReadReplyVersions(first).Select(r => r.Number));

        store.SetInheritance(target, source, true);
        store.SelectReplyVersion(target, first, 1);
        store.CommitTurn(target, first, null, "", "后续", false, [], [], continuation: true, pending: true);
        Assert.False(store.SaveMemories(target, 0, first, [new("已过期的数据", [])], batch: before));
    }

    private sealed class BrokenStream : IChatModel
    {
        public Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct) =>
            throw new InvalidOperationException();
        public Task<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, Action<string> chunk, CancellationToken ct)
        {
            chunk("半段预览");
            return Task.FromException<string>(new HttpRequestException("断流"));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private sealed class WikiHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Null(request.Headers.Authorization);
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"query":{"pages":[{"title":"青岚","extract":"资料专用词"}]}}
                    """)
            });
        }
    }

    private sealed class ScriptedModel : IChatModel
    {
        public List<string> Replies { get; } = [];
        public List<string> Memories { get; } = [];
        public List<string> Summaries { get; } = [];
        public bool FailReply { get; init; }
        public bool TrackPresence { get; init; }
        public string Reply { get; init; } = "续写正文";

        public Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
        {
            var input = string.Join("\n", messages.Select(message => message.Content));
            if (purpose == ChatPurpose.Reply)
            {
                if (FailReply)
                    throw new InvalidOperationException("合成故障");
                Replies.Add(input);
                return Task.FromResult(Reply);
            }
            if (purpose != ChatPurpose.Memory)
            {
                Summaries.Add(input);
                return Task.FromResult("摘要");
            }
            Memories.Add(input);
            if (!TrackPresence)
                return Task.FromResult("[]");
            var last = messages[^1].Content.Split('\n')[^1];
            var evidence = int.Parse(last[1..last.IndexOf(' ')]);
            return Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new { text = "守门人仍在场", keywords = new[] { "守门人" }, subject = "守门人", attribute = "state:presence", evidence }
            }));
        }
    }
}
