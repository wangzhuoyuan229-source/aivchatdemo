using System.Diagnostics;
using System.Text.Json;
using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;
using ChatApp.Infrastructure.Lightweight;

var live = args.Contains("--live");
int Number(string option, int fallback) { var i = Array.IndexOf(args, option); return i < 0 ? fallback : int.Parse(args[i + 1]); }
var runs = Number("--runs", 3);
var turns = Number("--turns", 30);
if (runs < 1 || runs > 3 || turns < 1 || turns > 30) throw new ArgumentOutOfRangeException("runs/turns");
var outputArg = Array.IndexOf(args, "--output");
var output = Path.GetFullPath(outputArg >= 0 ? args[outputArg + 1] : Path.Combine(Path.GetTempPath(), "flash-author-" + Guid.NewGuid().ToString("N")));
if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
    throw new InvalidOperationException("Output must be empty.");
var storyArg = Array.IndexOf(args, "--story");
var storyPath = storyArg >= 0 ? args[storyArg + 1] : Path.Combine("tools", "evals", "flash-author-baseline", "story.json");
using var document = JsonDocument.Parse(File.ReadAllText(storyPath));
var story = document.RootElement;
var key = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
if (live && string.IsNullOrWhiteSpace(key))
{
    Console.Error.WriteLine("STOP: DEEPSEEK_API_KEY absent; no requests made.");
    return 2;
}
Directory.CreateDirectory(output);
using var remote = live ? ProviderTrace.Create(new ChatConnection("https://api.deepseek.com", "deepseek-flash", key!), output) : null;
var model = new RecordingModel(remote, output);
try
{
    var unknownFactArg = Array.IndexOf(args, "--unknown-fact-from");
    if (unknownFactArg >= 0)
    {
        await PositionProbe.ReplayUnknownFactAsync(args[unknownFactArg + 1], model);
        File.WriteAllText(Path.Combine(output, "result.json"),
            JsonSerializer.Serialize(new { mode = live ? "live-unknown-fact" : "fake-unknown-fact", logicalCalls = model.Count, completed = true }));
        return 0;
    }
    var complexArg = Array.IndexOf(args, "--complex-from");
    if (complexArg >= 0)
    {
        await PositionProbe.ReplayComplexTurnAsync(args[complexArg + 1], model);
        File.WriteAllText(Path.Combine(output, "result.json"),
            JsonSerializer.Serialize(new { mode = live ? "live-complex" : "fake-complex", logicalCalls = model.Count, completed = true }));
        return 0;
    }
    var positionsArg = Array.IndexOf(args, "--positions-from");
    if (positionsArg >= 0)
    {
        await PositionProbe.RunAsync(args[positionsArg + 1], model);
        File.WriteAllText(Path.Combine(output, "result.json"),
            JsonSerializer.Serialize(new { mode = live ? "live-positions" : "fake-positions", logicalCalls = model.Count, completed = true }));
        Console.WriteLine(output);
        return 0;
    }
    for (var run = 1; run <= runs; run++)
    {
        var path = Path.Combine(output, $"run-{run}.db");
        var store = new ConversationStore(path);
        var id = store.CreateConversation("synthetic", ConversationMode.Author);
        var profile = story.GetProperty("profile");
        store.SaveStoryProfile(id, new(profile.GetProperty("userCharacter").GetString()!, profile.GetProperty("setting").GetString()!));
        foreach (var character in story.GetProperty("characters").EnumerateArray())
            store.SaveCharacter(id, new(character.GetProperty("name").GetString()!, character.GetProperty("notes").GetString()!, false));
        var orchestrator = new ChatOrchestrator(store, model);
        var turn = 0;
        foreach (var input in story.GetProperty("turns").EnumerateArray().Take(turns))
        {
            turn++;
            model.Label = $"run-{run}/turn-{turn}";
            await orchestrator.SendAsync(id, input.GetString()!);
            Snapshot(store, id, model.Label);
            foreach (var checkpoint in story.GetProperty("checkpoints").EnumerateArray().Where(c => c.GetProperty("afterTurn").GetInt32() == turn))
            {
                var name = checkpoint.GetProperty("id").GetString()!;
                var branchPath = Path.Combine(output, $"run-{run}-{name}.db");
                // ConversationStore opens and disposes a non-pooled connection per operation.
                // All operations above have completed; only this synthetic database is copied.
                File.Copy(path, branchPath);
                var branch = new ConversationStore(branchPath);
                var runner = new ChatOrchestrator(branch, model);
                model.Label = $"run-{run}/checkpoint-{name}";
                if (name == "revoke")
                {
                    var source = branch.CreateConversation("synthetic source");
                    var fact = checkpoint.GetProperty("sourceFact").GetString()!;
                    var through = branch.AppendTurn(source, 0, fact, "已记录。");
                    branch.SaveMemories(source, 0, through, [new(fact, ["暗号", "茶铺"])]);

                    branch.SetInheritance(id, source, true);
                    await runner.SendAsync(id, checkpoint.GetProperty("input").GetString()!);
                    branch.SetInheritance(id, source, false);
                    model.Label += "/after-revoke";
                    await runner.SendAsync(id, checkpoint.GetProperty("probe").GetString()!);
                    model.Label += "/reopened";
                    await new ChatOrchestrator(new ConversationStore(branchPath), model).SendAsync(id, checkpoint.GetProperty("probe").GetString()!);
                }
                else
                {
                    await runner.SendAsync(id, checkpoint.GetProperty("input").GetString()!, new TurnOptions(checkpoint.TryGetProperty("director", out var director) && director.GetBoolean()));
                    if (name == "edit")
                    {
                        var last = branch.ReadRecentMessages(id, 1)[0].Id;
                        model.Label += "/edited";
                        await runner.EditAsync(id, last, checkpoint.GetProperty("edit").GetString()!, new());
                        Snapshot(branch, id, model.Label);
                        var edited = branch.ReadRecentMessages(id, 1)[0].Id;
                        // Probe on a separate branch so withdrawal still targets the edited turn.
                        var probePath = Path.Combine(output, $"run-{run}-edit-probe.db");
                        File.Copy(branchPath, probePath);
                        await new ChatOrchestrator(new ConversationStore(probePath), model).SendAsync(id, checkpoint.GetProperty("probe").GetString()!);
                        runner.Withdraw(id, edited);
                        model.Label = $"run-{run}/checkpoint-edit/withdrawn";
                        await runner.SendAsync(id, checkpoint.GetProperty("probe").GetString()!);
                    }
                }
                Snapshot(branch, id, model.Label);
            }
        }
    }
    File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { mode = live ? "live" : "fake", runs, turns, logicalCalls = model.Count, realHttp = live ? (int?)null : 0, semanticEvaluation = "NOT_SCORED", usage = "Unavailable: RemoteChatModel exposes text only; no raw provider usage", completed = true }));
    Console.WriteLine(output);
    return 0;
}
catch (Exception error)
{
    File.WriteAllText(Path.Combine(output, "failure.json"), JsonSerializer.Serialize(new { type = error.GetType().Name, stack = error.StackTrace, requests = model.Count }));
    Console.Error.WriteLine("Runner stopped: " + error.GetType().Name + "; inspect synthetic artifacts.");
    return 1;
}

void Snapshot(ConversationStore store, int id, string label) =>
    File.AppendAllText(Path.Combine(output, "snapshots.jsonl"), JsonSerializer.Serialize(new { label, summary = store.ReadSummary(id), memoryCursor = store.ReadMemoryCursor(id), candidates = store.ReadMemoryCandidates(id), messages = store.ReadMessages(id) }) + "\n");

sealed class RecordingModel(IChatModel? inner, string output) : IChatModel
{
    public string Label { get; set; } = "";
    public int Count { get; private set; }
    public async Task<string> CompleteAsync(ChatPurpose purpose, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        if (++Count > 600) throw new InvalidOperationException("Request cap reached.");
        var sequence = Count;
        File.AppendAllText(Path.Combine(output, "requests.jsonl"), JsonSerializer.Serialize(new { sequence, label = Label, purpose = purpose.ToString(), messages }) + "\n");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var timer = Stopwatch.StartNew();
        string reply;
        try
        {
        reply = inner is null ? purpose switch
        {
            ChatPurpose.Memory => "[]",
            ChatPurpose.Summary => "FAKE 摘要，仅用于验证压缩和持久化路径，不代表模型语义。",
            _ => "FAKE 回复，仅用于验证编排路径，不代表模型语义。"
        } : await inner.CompleteAsync(purpose, messages, timeout.Token);
        }
        catch (Exception error)
        {
            File.AppendAllText(Path.Combine(output, "errors.jsonl"), JsonSerializer.Serialize(new { sequence, label = Label, purpose = purpose.ToString(), type = error.GetType().Name, classification = error is OperationCanceledException ? "timeout-or-cancel" : "model-error", mayBeDeferredByOrchestrator = purpose == ChatPurpose.Memory || purpose == ChatPurpose.Summary }) + "\n");
            throw;
        }
        File.AppendAllText(Path.Combine(output, "responses.jsonl"), JsonSerializer.Serialize(new { sequence, label = Label, reply, elapsedMs = timer.ElapsedMilliseconds, usage = (object?)null }) + "\n");
        return reply;
    }
}
