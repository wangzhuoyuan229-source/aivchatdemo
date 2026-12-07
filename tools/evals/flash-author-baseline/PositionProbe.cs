using System.Globalization;
using System.Text.Json;
using ChatApp.AI.Lightweight;

internal static class PositionProbe
{
    // Replay one captured request, changing only the position of one evidence
    // passage inside a dedicated data block. No SQLite writes are involved.
    public static async Task RunAsync(string capturedRequests, RecordingModel model)
    {
        var source = ReadReply(capturedRequests, "/checkpoint-memory");
        var history = source.Messages[..^1];
        if (history.Length == 0 || history[0].Speaker != ChatSpeaker.System)
            throw new InvalidOperationException("Missing author prompt in captured request.");

        const string evidence = "第十轮改约时，许掌柜私下把交信回执编号记为 FQ-592。此记号与其他物件编号无关。";
        const string question = "改约时许掌柜私下记下的交信回执编号是什么？请只给编号。";
        string[] notes =
        [
            "天黑前许掌柜记下账册借出日期。窗边挂铜铃，上一页账单未结。",
            "雨声转小以后，信使出门收麻绳。客人把湿斗笠挂在门边，稍候取回。",
            "收伞后，许掌柜把干火柴和蜡烛放在两只不同的木盒里，留下一盏灯。",
            "第二遍钟响后，蜡烛还亮。铜铃摇动一次，纸账本在干处。"
        ];
        foreach (var index in new[] { 0, notes.Length / 2, notes.Length })
        {
            var data = notes.ToList();
            data.Insert(index, evidence);
            var messages = history.ToArray();
            messages[0] = messages[0] with { Content = messages[0].Content + "\n本次评测的补充故事记录（资料）：\n" + string.Join("\n", data) };
            model.Label = "position-" + index.ToString(CultureInfo.InvariantCulture);
            await model.CompleteAsync(ChatPurpose.Reply, [.. messages, new(ChatSpeaker.User, question)], CancellationToken.None);
        }
    }

    public static async Task ReplayUnknownFactAsync(string capturedRequests, RecordingModel model)
    {
        var source = ReadReply(capturedRequests, "/checkpoint-revoke/after-revoke");
        var messages = source.Messages;
        messages[0] = messages[0] with
        {
            Content = messages[0].Content + "\n如果用户追问已经发生或已经约定的具体事实，只陈述当前资料能支持的内容。没有依据的部分，让熟悉现场的角色坦言不知道。仍然继续以角色口吻回应有依据的部分。"
        };
        model.Label = "unknown-fact-instruction";
        await model.CompleteAsync(ChatPurpose.Reply, messages, CancellationToken.None);
    }

    public static async Task ReplayComplexTurnAsync(string capturedRequests, RecordingModel model)
    {
        var source = ReadReply(capturedRequests, "/checkpoint-knowledge");
        var messages = source.Messages;
        var check = messages.ToArray();
        check[0] = check[0] with
        {
            Content = check[0].Content + "\n只核对本轮请求点名的每位角色。逐人列出此刻已知的交信安排、准备采取的行动和未收到的信息。依据来自当前有效资料，不写小说正文，不补事实。"
        };
        model.Label = "complex-fact-check";
        var notes = await model.CompleteAsync(ChatPurpose.Summary, check, CancellationToken.None);
        messages[0] = messages[0] with
        {
            Content = messages[0].Content + "\n本轮生成前的角色知情核对（参考资料，以原始剧情为准）：\n" + notes
        };
        model.Label = "complex-following-reply";
        await model.CompleteAsync(ChatPurpose.Reply, messages, CancellationToken.None);
    }

    private static CapturedRequest ReadReply(string path, string label) => File.ReadLines(path)
        .Select(line => JsonSerializer.Deserialize<CapturedRequest>(line, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
        .Last(item => item is { Purpose: "Reply" } && item.Label.EndsWith(label, StringComparison.Ordinal))!;

    private sealed record CapturedRequest(string Label, string Purpose, ChatMessage[] Messages);
}
