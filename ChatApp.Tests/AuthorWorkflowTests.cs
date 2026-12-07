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

    [Theory]
    [InlineData(429, "{}", "访问受限")]
    [InlineData(200, "{", "无法解析")]
    [InlineData(200, "{\"error\":{\"code\":\"readapidenied\"}}", "访问受限")]
    public async Task Lore_no_result_does_not_hide_transport_or_format_failures(int status, string body, string message)
    {
        using var http = new WikiHandler { Status = (HttpStatusCode)status, Body = body };
        using var search = new MoegirlSearch(http);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => search.SearchAsync(new("青岚"), default));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public async Task Automatic_lore_search_keeps_an_exact_candidate_when_another_source_fails()
    {
        using var failed = new WikiHandler { Status = HttpStatusCode.TooManyRequests };
        using var available = new WikiHandler { Body = """{"query":{"pages":[{"title":"青岚","extract":"《山城纪》角色"}]}}""" };
        using var search = new LoreSearchService(failed, available);
        var result = Assert.Single(await search.SearchAsync(new("青岚", "山城纪"), default));
        Assert.Equal("青岚", result.Title);
        Assert.Equal("zh.wikipedia.org", new Uri(result.Url).Host);
        Assert.Single(failed.Requests);
        Assert.Single(available.Requests);
        Assert.All(failed.Requests.Concat(available.Requests),
            request => Assert.Contains("青岚 山城纪", Uri.UnescapeDataString(request.Query)));
    }

    [Fact]
    public async Task Lore_picks_an_explicit_local_story_variant_without_sending_the_hint_to_sites()
    {
        using var first = new WikiHandler
        {
            Body = """{"query":{"pages":[{"title":"青岚","extract":"《山城纪》基础档案"},{"title":"青岚（晚年）","extract":"《山城纪》晚年资料"}]}}"""
        };
        using var second = new WikiHandler { Status = HttpStatusCode.TooManyRequests };
        using var search = new LoreSearchService(first, second);
        var result = Assert.Single(await search.SearchAsync(new("青岚", "山城纪", "时间线为晚年，私密备注"), default));
        Assert.Equal("青岚（晚年）", result.Title);
        Assert.All(first.Requests.Concat(second.Requests), request =>
        {
            Assert.DoesNotContain("私密备注", Uri.UnescapeDataString(request.Query));
            Assert.DoesNotContain("晚年", Uri.UnescapeDataString(request.Query));
        });
    }

    [Fact]
    public async Task Lore_with_a_fixed_stage_does_not_auto_use_an_unmatched_candidate()
    {
        using var first = new WikiHandler { Body = """{"query":{"pages":[{"title":"青岚","extract":"《山城纪》的基础档案"}]}}""" };
        using var second = new WikiHandler { Status = HttpStatusCode.TooManyRequests };
        using var search = new LoreSearchService(first, second);
        Assert.Empty(await search.SearchAsync(new("青岚", "山城纪", "时间线为晚年"), default));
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
    public void Extracted_memory_records_the_exact_evidence_version()
    {
        var store = Open();
        var id = store.CreateConversation("来源版本");
        var reply = store.CommitTurn(id, 0, null, "记录", "初版", false, [], [], pending: true);
        store.AddReplyVersion(id, reply, store.GetConversation(id)!.Revision, "新版", [], []);
        var tail = store.AppendTurn(id, reply, "确认", "已记下");
        Assert.True(store.SaveMemories(id, 0, tail, [new("来源是新版", ["新版"], Evidence: reply)]));
        var fact = Assert.Single(Open().ReadRecallCandidates(id));
        Assert.Equal(reply, fact.Evidence);
        Assert.Equal(1, fact.EvidenceVersion);
    }

    [Fact]
    public void Original_agreement_stays_distinct_from_the_latest_agreement()
    {
        var store = Open();
        var id = store.CreateConversation("约定");
        var first = store.AppendTurn(id, 0, "起初去北港", "确认北港");
        var second = store.AppendTurn(id, first, "改去东门", "确认东门");
        Assert.True(store.SaveMemories(id, 0, first,
        [
            new("原约北港", ["约定"], "交信", "state:agreement-original"),
            new("现约北港", ["约定"], "交信", "state:agreement-current")
        ]));
        Assert.True(store.SaveMemories(id, first, second,
        [
            new("误写为原约东门", ["约定"], "交信", "state:agreement-original"),
            new("现约东门", ["约定"], "交信", "state:agreement-current")
        ]));
        var facts = Open().ReadRecallCandidates(id);
        Assert.Equal("原约北港", Assert.Single(facts, x => x.Attribute == "state:agreement-original").Text);
        Assert.Equal("现约东门", Assert.Single(facts, x => x.Attribute == "state:agreement-current").Text);
    }

    [Fact]
    public async Task Background_summary_can_finish_while_foreground_appends_a_turn()
    {
        var store = Open();
        var id = store.CreateConversation("并发整理");
        var tail = 0;
        for (var i = 0; i < 10; i++)
            tail = store.AppendTurn(id, tail, $"用户 {i}", $"回复 {i}");
        var existingTail = tail;
        var model = new ConcurrentSummaryModel(() =>
            store.AppendTurn(id, existingTail, "新消息", "新回复"));
        await new ChatOrchestrator(store, model, interactive: true).OrganizeAsync(id, CancellationToken.None);
        Assert.NotNull(store.ReadSummary(id));
        Assert.Equal("已确认的前文", store.ReadSummary(id)!.Text);
    }

    private sealed class ConcurrentSummaryModel(Action append) : IChatModel
    {
        private bool first = true;

        public Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
        {
            if (purpose != ChatPurpose.Summary)
                return Task.FromResult("[]");
            if (first)
            {
                first = false;
                append();
            }
            return Task.FromResult("已确认的前文");
        }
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

    [Fact]
    public async Task Manual_correction_survives_reopen_and_locked_history_can_be_superseded()
    {
        var store = Open();
        var id = store.CreateConversation("手动记忆");
        var first = store.AppendTurn(id, 0, "负责人是甲", "原记录");
        Assert.True(store.SaveMemories(id, 0, first, [new("负责人是甲", ["负责人"], "负责人", "state:role")]));
        var original = Assert.Single(store.ListLocalMemoryHistory(id));
        var corrected = store.CorrectLocalMemory(id, original.Id, "负责人是乙");
        store.SetLocalMemoryLock(id, corrected, true);
        store = Open();
        Assert.Equal("负责人是乙", Assert.Single(store.ReadRecallCandidates(id)).Text);
        Assert.True(Assert.Single(store.ListLocalMemoryHistory(id), x => x.Id == corrected).Locked);

        var model = new ScriptedModel();
        await new ChatOrchestrator(store, model, interactive: true).SendAsync(id, "负责人是谁");
        Assert.Contains("用户纠正", model.Replies[^1]);
        Assert.Contains("负责人是乙", model.Replies[^1]);
        var checkedTail = store.ReadMessages(id)[^1].Id;

        var rumor = store.AppendTurn(id, checkedTail, "有什么消息", "听说负责人似乎换了");
        Assert.True(store.SaveMemories(id, first, rumor, [new("负责人成了丁", ["负责人"], "负责人", "state:role", rumor)]));
        Assert.Equal("负责人是乙", Assert.Single(store.ReadRecallCandidates(id)).Text);
        var second = store.AppendTurn(id, rumor, "负责人正式变为丙", "已确认");
        var input = store.ReadMessages(id, rumor, second).First();
        Assert.True(store.SaveMemories(id, rumor, second, [new("负责人正式变为丙", ["负责人"], "负责人", "state:role", input.Id)]));
        Assert.Equal("负责人正式变为丙", Assert.Single(Open().ReadRecallCandidates(id)).Text);
        Assert.Contains(Open().ListLocalMemoryHistory(id), x => x.Id == corrected && x.Locked && !x.Current);
    }

    [Fact]
    public async Task Forgetting_keeps_history_visible_and_removes_old_material_from_model_requests()
    {
        var store = Open();
        var id = store.CreateConversation();
        var secret = store.AppendTurn(id.Id, 0, "暗号是紫藤", "我记住了花名");
        var retelling = store.AppendTurn(id.Id, secret, "接头口令就是那朵紫藤", "已写下");
        var other = store.AppendTurn(id.Id, retelling, "铜匣在柜", "好");
        var messages = store.ReadMessages(id.Id);
        Assert.True(store.SaveMemories(id.Id, 0, other,
        [
            new("暗号是紫藤", ["暗号"], "信使", "暗号", messages[0].Id),
            new("接头用紫藤", ["暗号", "接头"], "交接", "通行条件", messages[2].Id),
            new("铜匣在柜", ["铜匣"], "铜匣", "位置", messages[4].Id)
        ]));
        Assert.True(store.SaveSummary(id.Id, 0, other, "暗号是紫藤，铜匣在柜"));
        var memory = store.ListLocalMemoryHistory(id.Id).Single(x => x.Fact.Subject == "信使");
        store.ForgetLocalMemory(id.Id, memory.Id);
        store = Open();
        Assert.Contains(store.ReadMessages(id.Id), x => x.Content == "暗号是紫藤");
        Assert.Null(store.ReadSummary(id.Id));
        Assert.DoesNotContain(store.ListLocalMemoryHistory(id.Id), x => x.Fact.Text.Contains("紫藤"));
        var model = new ScriptedModel();
        await new ChatOrchestrator(store, model, interactive: true).SendAsync(id.Id, "暗号和铜匣在哪儿");
        Assert.Contains("已遗忘旧剧情", model.Replies[^1]);
        Assert.DoesNotContain("紫藤", model.Replies[^1]);
        Assert.DoesNotContain("我记住了花名", model.Replies[^1]);
        Assert.Contains("铜匣在柜", model.Replies[^1]);
        var draft = store.ReadTitleDraft(id.Id);
        Assert.DoesNotContain("紫藤", (draft?.UserText ?? "") + draft?.ReplyText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Conflicting_preview_is_never_committed_and_only_complex_turn_can_correct(bool complex)
    {
        var store = Open();
        var id = store.CreateConversation("未交信");
        var model = new ConflictModel();
        var chat = new ChatOrchestrator(store, model, interactive: true);
        var previews = new List<string>();
        var generation = chat.StreamAsync(id, "不要替我交出信。", new TurnOptions(Complex: complex),
            null, previews.Add, default);
        if (complex)
        {
            Assert.Equal("（你仍握着信。）", await generation);
            Assert.Equal("（你仍握着信。）", store.ReadMessages(id)[^1].Content);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => generation);
            Assert.Empty(store.ReadMessages(id));
        }
        Assert.Single(previews);
        Assert.Equal(complex ? 2 : 1, model.Calls);
    }

    [Theory]
    [InlineData("不要把伞交给来客，信可以交。", "（你把信递给了来客。）", false)]
    [InlineData("不要打开窗，信已经可以拆开。", "（你拆开了信封。）", false)]
    [InlineData("不要替我交出信。", "（你没有回答，但你把信递给了来客。）", true)]
    [InlineData("不要替我交出信。", "（你准备把信递给来客。）", false)]
    public void Reply_conflict_requires_affirmative_action_on_the_protected_object(string prompt, string reply, bool expected)
    {
        Assert.Equal(expected, ReplyConsistencyCheck.FindConflict(prompt, reply) is not null);
    }

    [Fact]
    public async Task Explicit_confidentiality_persists_across_restart_until_the_user_lifts_it()
    {
        var store = Open();
        var id = store.CreateConversation("保密");
        var original = store.AppendTurn(id, 0, "不要告诉陆「暗号是紫藤」。", "已记下。");
        var model = new ScriptedModel { Reply = "（许对陆说：暗号是紫藤。）" };
        var chat = new ChatOrchestrator(Open(), model, interactive: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => chat.SendAsync(id, "许和陆闲聊。"));
        Assert.Equal(original, store.ReadMessages(id)[^1].Id);
        Assert.Equal(model.Reply, await chat.SendAsync(id, "现在可以告诉陆「暗号是紫藤」。"));
    }

    private sealed class ConflictModel : IChatModel
    {
        public int Calls { get; private set; }

        public Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Calls == 1 ? "（你把信递给了来客。）" : "（你仍握着信。）");
        }
    }

    [Fact]
    public async Task Memory_extraction_sees_existing_subject_keys_when_processing_a_change()
    {
        var store = Open();
        var id = store.CreateConversation("稳定事项");
        var first = store.AppendTurn(id, 0, "运送约在码头", "收到");
        Assert.True(store.SaveMemories(id, 0, first, [new("运送原定在码头", ["运送"], "既有运送事项", "state:agreement-original")]));
        store.AppendTurn(id, first, "运送地点改成车站", "已确认");
        var model = new ScriptedModel();
        await new ChatOrchestrator(store, model, interactive: true).OrganizeAsync(id, default);
        Assert.Contains("既有运送事项", Assert.Single(model.Memories));
        Assert.Contains("运送地点改成车站", Assert.Single(model.Memories));
    }

    [Fact]
    public async Task Reply_keeps_confirmed_user_change_between_stale_summary_and_recent_history()
    {
        var store = Open();
        var id = store.CreateConversation("远行");
        var first = store.AppendTurn(id, 0, "交货原定在桥头。", "我记下了。");
        Assert.True(store.SaveSummary(id, 0, first, "当前安排：在桥头交货。"));
        var tail = store.AppendTurn(id, first, "我把交货地点从桥头改到钟楼，只当面告诉了林。", "林听清楚了。");
        for (var i = 0; i < 18; ++i)
            tail = store.AppendTurn(id, tail, $"街景 {i}。", "天色渐暗。");

        var model = new ScriptedModel();
        var chat = new ChatOrchestrator(store, model, interactive: true);
        await chat.SendAsync(id, "请写林按现约出发。");
        var request = Assert.Single(model.Replies);
        Assert.Contains("我把交货地点从桥头改到钟楼，只当面告诉了林。", request);
        Assert.Contains("用户剧情变更原文", request);
    }

    [Fact]
    public async Task Removed_agreement_change_is_excluded_when_regenerating_edited_turn()
    {
        var store = Open();
        var id = store.CreateConversation("换位置");
        var first = store.AppendTurn(id, 0, "交货原定在桥头。", "我记下了。");
        var tail = store.AppendTurn(id, first, "交货地点从桥头改到钟楼。", "明白。");
        var model = new ScriptedModel();
        var chat = new ChatOrchestrator(store, model, interactive: true);

        await chat.StreamAsync(id, "我已经决定，交货地点改到谷仓。", new TurnOptions(), tail, _ => { }, default);
        var request = Assert.Single(model.Replies);
        Assert.Contains("本轮替换原用户消息", request);
        Assert.DoesNotContain("交货地点从桥头改到钟楼", request);
    }

    [Fact]
    public async Task Revoked_question_answers_unknown_without_sending_that_question_to_the_model()
    {
        var store = Open();
        var source = store.CreateConversation("旧话本");
        var end = store.AppendTurn(source, 0, "暗号是紫藤", "知道了。");
        Assert.True(store.SaveMemories(source, 0, end, [new("暗号是紫藤", ["暗号"])]));
        var target = store.CreateConversation("本地故事");
        store.SetInheritance(target, source, true);
        var memoryId = Assert.Single(store.ReadMemoryCandidates(target)).Id;
        store.CommitTurn(target, 0, null, "谈谈暗号", "原暗号是紫藤", false, [memoryId], []);
        store.SetInheritance(target, source, false);

        var model = new ScriptedModel { Reply = "\"铜匣在柜。\"" };
        var chat = new ChatOrchestrator(store, model, interactive: true);
        var reply = await chat.SendAsync(target, "那个暗号是什么？铜匣在哪里？");
        Assert.Contains("我不知道", reply);
        Assert.Contains("铜匣在柜", reply);
        var request = Assert.Single(model.Replies);
        Assert.DoesNotContain("那个暗号是什么", request);
        Assert.DoesNotContain("紫藤", request);
        Assert.Contains("铜匣在哪里", request);
        var follow = await chat.SendAsync(target, "那个暗号是什么？");
        Assert.Contains("我不知道", follow);
        Assert.Single(model.Replies);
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
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        public string? Body { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Null(request.Headers.Authorization);
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body ?? """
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
