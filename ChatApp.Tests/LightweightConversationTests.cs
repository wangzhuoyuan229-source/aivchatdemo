using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Lightweight;
using Xunit;

namespace ChatApp.Tests;

public sealed class LightweightConversationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    private ConversationStore Open() => new(Path.Combine(directory, "chatapp-lite.db"));

    [Fact]
    public void Key_autofill_remembers_custom_settings_and_never_guesses_generic_keys()
    {
        var store = Open();
        store.SaveSettings(new("https://example.org", "my-custom-model", "first-placeholder"));
        store.SaveSettings(new("https://other.example.org", "another-model", "second-placeholder"));
        var reopened = Open();
        Assert.Equal(("https://example.org/v1", "my-custom-model"), reopened.FindKeyProfile("first-placeholder"));
        Assert.Null(reopened.FindKeyProfile("unknown-placeholder"));
        Assert.Null(ChatProvider.Suggest("sk-generic-placeholder"));
        Assert.Equal("https://openrouter.ai/api/v1", ChatProvider.Suggest("sk-or-v1-placeholder")?.Endpoint);
        Assert.Equal("https://api.openai.com/v1", ChatProvider.Suggest("sk-proj-placeholder")?.Endpoint);
        Assert.Equal("another-model", reopened.LoadSettings()?.Model);
        Assert.Equal("second-placeholder", reopened.LoadSettings()?.ApiKey);
    }

    [Fact]
    public void Fresh_database_has_no_conversations_or_settings_and_hiding_keeps_records()
    {
        var store = Open();
        Assert.Empty(store.ListConversations());
        Assert.Null(store.LoadSettings());

        var source = store.CreateConversation("原名");
        var target = store.CreateConversation("目标");
        var end = store.AppendTurn(source, 0, "使用红松框架", "知道了");
        Assert.True(store.SaveSummary(source, 0, end, "红松框架"));
        Assert.True(store.SaveMemories(source, 0, end, [new("使用红松框架", ["红松"])]));
        var memory = Assert.Single(store.ListMemoryChoices(target));
        store.SetMemoryReference(target, memory.Id, enabled: true);
        store.Rename(source, "新名");
        store.Hide(source);
        store.Hide(source);

        store = Open();
        Assert.Equal(target, Assert.Single(store.ListConversations()).Id);
        Assert.Equal(source, Assert.Single(store.ListConversations(archived: true)).Id);
        Assert.Null(store.GetConversation(source));
        Assert.Equal(2, store.ReadMessages(source).Count);
        Assert.Equal(end, store.ReadSummary(source)!.ThroughMessageId);
        Assert.Equal(end, store.ReadMemoryCursor(source));
        var retained = Assert.Single(store.ListMemoryChoices(target));
        Assert.True(retained.Selected);
        Assert.Equal("新名", retained.SourceTitle);
    }

    [Fact]
    public async Task Only_related_selected_memory_enters_the_target_request()
    {
        var store = Open();
        var source = store.CreateConversation("项目 A");
        var target = store.CreateConversation("项目 B");
        var other = store.CreateConversation("项目 C");
        var origin = store.AppendTurn(source, 0, "项目用 Maven，周五交稿。", "知道了");
        Assert.True(store.SaveMemories(source, 0, origin,
            [new("项目用 Maven", ["构建", "打包"]), new("周五交稿", ["交稿", "打包"])]));
        var chosen = store.ListMemoryChoices(target).Single(m => m.Content.Contains("Maven"));
        store.SetMemoryReference(target, chosen.Id, true);

        store = Open();
        var model = new FakeModel();
        var orchestrator = new ChatOrchestrator(store, model);
        await orchestrator.SendAsync(target, "这个项目怎么打包？");
        Assert.Contains("Maven", model.LastReplySystemPrompt);
        Assert.DoesNotContain("周五", model.LastReplySystemPrompt);
        await orchestrator.SendAsync(target, "帮我润色邮件");
        Assert.DoesNotContain("Maven", model.LastReplySystemPrompt);
        await orchestrator.SendAsync(other, "这个项目怎么打包？");
        Assert.DoesNotContain("Maven", model.LastReplySystemPrompt);
        store.SetMemoryReference(target, chosen.Id, false);
        await orchestrator.SendAsync(target, "这个项目怎么打包？");
        Assert.DoesNotContain("Maven", model.LastReplySystemPrompt);
    }

    [Fact]
    public async Task A_generic_shared_expression_does_not_recall_external_memory()
    {
        var store = Open();
        var source = store.CreateConversation("财务");
        var target = store.CreateConversation("图像");
        var end = store.AppendTurn(source, 0, "这个账户用于现金管理。", "已记录");
        Assert.True(store.SaveMemories(source, 0, end, [new("这个账户用于现金管理", ["现金管理"])]));
        store.SetMemoryReference(target, Assert.Single(store.ListMemoryChoices(target)).Id, true);
        var model = new FakeModel();
        await new ChatOrchestrator(store, model).SendAsync(target, "高斯模糊用于什么？");
        Assert.DoesNotContain("现金管理", model.LastReplySystemPrompt);
    }

    [Fact]
    public async Task Compression_failure_retains_the_cursor_and_restart_reads_the_full_range()
    {
        var store = Open();
        var a = store.CreateConversation("A");
        var b = store.CreateConversation("B");
        var end = store.AppendTurn(a, 0, "关键项目编号是 ALPHA-7", "已记录");
        store.AppendTurn(b, 0, "B 独有资料", "B 回复");
        for (var i = 0; i < 5; i++)
            end = store.AppendTurn(a, end, $"A 消息 {i}", $"A 回复 {i}");
        var model = new FakeModel { FailCompression = true };
        await new ChatOrchestrator(store, model).SendAsync(a, "先说一件别的事");
        Assert.Null(store.ReadSummary(a));

        model.FailCompression = false;
        store = Open();
        await new ChatOrchestrator(store, model).SendAsync(a, "项目编号是什么");
        Assert.Contains("ALPHA-7", model.Calls.Last(c => c.Purpose == ChatPurpose.Summary).Messages[1].Content);
        Assert.DoesNotContain("B 独有资料", model.Calls.Last(c => c.Purpose == ChatPurpose.Summary).Messages[1].Content);
        Assert.Contains("ALPHA-7", model.LastReplySystemPrompt);
        var saved = Assert.IsType<ConversationSummary>(Open().ReadSummary(a));
        Assert.True(saved.ThroughMessageId > 0);
        Assert.False(store.SaveSummary(a, 0, saved.ThroughMessageId, "过期结果"));
        Assert.Equal(saved, Open().ReadSummary(a));
        var reply = model.Calls.Last(c => c.Purpose == ChatPurpose.Reply);
        Assert.Single(reply.Messages, m => m.Content == "项目编号是什么");
    }

    [Fact]
    public async Task Author_chat_extracts_memory_using_the_same_model_and_rejects_invalid_settings()
    {
        var store = Open();
        Assert.Throws<InvalidOperationException>(() =>
            store.SaveSettings(new("http://127.0.0.1/v1", "test-model", "placeholder")));
        store.SaveSettings(new("https://example.org", "test-model", "placeholder"));
        Assert.Equal("https://example.org/v1", Open().LoadSettings()!.Endpoint);

        var id = store.CreateConversation("计划");
        var model = new FakeModel { Extraction = """[{"text":"使用红松框架","keywords":["红松"],"evidence":1}]""" };
        var reply = await new ChatOrchestrator(store, model).SendAsync(id, "以后使用红松框架");
        Assert.Equal("测试回复", reply);
        Assert.Equal(new[] { ChatPurpose.Reply, ChatPurpose.Memory }, model.Calls.Select(c => c.Purpose));
        var other = store.CreateConversation("其他");
        Assert.Equal("使用红松框架", Assert.Single(Open().ListMemoryChoices(other)).Content);
    }

    [Fact]
    public async Task Author_edit_and_withdraw_use_only_effective_history()
    {
        var store = Open();
        var id = store.CreateConversation("故事", ConversationMode.Author);
        var model = new FakeModel();
        var chat = new ChatOrchestrator(store, model);
        await chat.SendAsync(id, "让信使进门", new TurnOptions(Director: true));
        var original = store.ReadMessages(id);
        await chat.EditAsync(id, original[^1].Id, "让店主进门", new TurnOptions());
        Assert.DoesNotContain(model.Calls.Last(c => c.Purpose == ChatPurpose.Reply).Messages,
            m => m.Content.Contains("信使", StringComparison.Ordinal));
        Assert.Contains("第一人称", model.LastReplySystemPrompt);
        var edited = Open().ReadMessages(id);
        Assert.Equal(2, edited.Count);
        Assert.True(edited[0].Director);
        chat.Withdraw(id, edited[^1].Id);
        Assert.Empty(Open().ReadMessages(id));
    }

    [Fact]
    public async Task Inheritance_is_direct_and_revocation_filters_saved_assistant_text()
    {
        var store = Open();
        var a = store.CreateConversation("A");
        var b = store.CreateConversation("B");
        var c = store.CreateConversation("C");
        var endB = store.AppendTurn(b, 0, "白桦地点", "B");
        var endC = store.AppendTurn(c, 0, "白桦编号", "C");
        Assert.True(store.SaveMemories(b, 0, endB, [new("白桦地点是北港", ["白桦"])]));
        Assert.True(store.SaveMemories(c, 0, endC, [new("白桦编号是 C-147", ["白桦"])]));
        store.SetInheritance(b, c, true);
        store.SetInheritance(a, b, true);
        var model = new FakeModel { Reply = "白桦地点是北港" };
        await new ChatOrchestrator(store, model).SendAsync(a, "白桦是什么？");
        Assert.Contains("北港", model.LastReplySystemPrompt);
        Assert.DoesNotContain("C-147", model.LastReplySystemPrompt);
        store.SetInheritance(a, b, false);
        Assert.Equal("白桦地点是北港", store.ReadMessages(a)[^1].Content);
        var next = new FakeModel();
        await new ChatOrchestrator(Open(), next).SendAsync(a, "再说一次");
        Assert.All(next.Calls.SelectMany(call => call.Messages), m => Assert.DoesNotContain("北港", m.Content));
    }

    [Fact]
    public void Disabling_inheritance_also_removes_individual_grants_from_that_source()
    {
        var store = Open();
        var target = store.CreateConversation("目标");
        var source = store.CreateConversation("来源");
        var other = store.CreateConversation("其他");
        foreach (var id in new[] { source, other })
        {
            var end = store.AppendTurn(id, 0, "记录", "已确认");
            Assert.True(store.SaveMemories(id, 0, end, [new($"事实 {id}", ["事实"])]));
        }
        foreach (var choice in store.ListMemoryChoices(target))
            store.SetMemoryReference(target, choice.Id, true);
        store.SetInheritance(target, source, true);
        store.SetInheritance(target, source, false);
        Assert.DoesNotContain(Open().ReadMemoryCandidates(target), item => item.SourceConversationId == source);
        Assert.Contains(Open().ReadMemoryCandidates(target), item => item.SourceConversationId == other);
        Assert.DoesNotContain(Open().ListMemoryChoices(target), item => item.SourceConversationId == source && item.Selected);
    }

    [Fact]
    public async Task Interactive_reply_does_not_wait_for_summary_backlog()
    {
        var store = Open();
        var id = store.CreateConversation("积压");
        var tail = 0;
        for (var i = 0; i < 24; i++)
            tail = store.AppendTurn(id, tail, $"旧输入 {i}", $"旧回复 {i}");
        var model = new FakeModel();
        await new ChatOrchestrator(store, model, interactive: true).StreamAsync(
            id, "下一步", new TurnOptions(), null, _ => { }, CancellationToken.None);
        Assert.Equal(ChatPurpose.Reply, Assert.Single(model.Calls).Purpose);
        Assert.Contains(model.Calls[0].Messages, m => m.Content == "旧回复 23");
    }

    [Fact]
    public async Task Explicit_story_question_prefers_old_relevant_state_to_unrelated_recent_state()
    {
        var store = Open();
        var id = store.CreateConversation("旧约");
        var tail = store.AppendTurn(id, 0, "最初约定", "已经确认");
        Assert.True(store.SaveMemories(id, 0, tail,
            [new("最初交信约在北港", ["交信"], "交信", "state:agreement-original")]));
        for (var i = 0; i < 14; i++)
        {
            var previous = tail;
            tail = store.AppendTurn(id, tail, $"背景 {i}", "已经确认");
            Assert.True(store.SaveMemories(id, previous, tail,
                [new($"摆设 {i} 在柜台", ["摆设"], $"摆设 {i}", "state:location")]));
        }
        var model = new FakeModel();
        await new ChatOrchestrator(store, model, interactive: true).StreamAsync(
            id, "最初约在哪里交信？", new TurnOptions(), null, _ => { }, CancellationToken.None);
        Assert.Contains("北港", model.LastReplySystemPrompt);
    }

    [Fact]
    public async Task Revoked_memory_adds_an_unknown_instruction_without_exposing_the_old_answer()
    {
        var store = Open();
        var target = store.CreateConversation("目标");
        var source = store.CreateConversation("来源");
        var old = store.AppendTurn(source, 0, "暗号", "紫藤");
        Assert.True(store.SaveMemories(source, 0, old, [new("暗号是紫藤", ["暗号"])]));
        store.SetInheritance(target, source, true);
        var model = new FakeModel { Reply = "暗号是紫藤" };
        var chat = new ChatOrchestrator(store, model, interactive: true);
        await chat.SendAsync(target, "暗号是什么？");
        store.SetInheritance(target, source, false);
        await chat.SendAsync(target, "之前的暗号，还记得吗？");
        Assert.Contains("本轮提及的一项旧资料已不可用", model.LastReplySystemPrompt);
        Assert.DoesNotContain("紫藤", model.LastReplySystemPrompt);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private sealed class FakeModel : IChatModel
    {
        public string Reply { get; init; } = "测试回复";
        public bool FailCompression { get; set; }
        public string Extraction { get; init; } = "[]";
        public List<ModelCall> Calls { get; } = [];
        public string LastReplySystemPrompt => Calls.Last(c => c.Purpose == ChatPurpose.Reply).Messages[0].Content;

        public Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
        {
            Calls.Add(new(purpose, messages.ToArray()));
            if (purpose == ChatPurpose.Summary && FailCompression)
                throw new HttpRequestException("合成压缩故障");
            return Task.FromResult(purpose switch
            {
                ChatPurpose.Summary => "关键项目编号是 ALPHA-7",
                ChatPurpose.Memory => Extraction,
                _ => Reply
            });
        }
    }

    private sealed record ModelCall(ChatPurpose Purpose, IReadOnlyList<ChatMessage> Messages);
}
