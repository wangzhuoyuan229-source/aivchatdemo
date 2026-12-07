using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using ChatApp.Core.Lightweight;
using ChatApp.Infrastructure.Lightweight;

namespace ChatApp.AI.Lightweight;

internal sealed partial class ConversationMemoryService(ConversationStore store, IChatModel model)
{
    private static readonly JsonSerializerOptions KeyJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly HashSet<string> CommonTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        "这个", "那个", "什么", "怎么", "怎样", "如何", "项目", "当前", "可以", "我们", "需要",
        "用于", "使用", "进行", "一个", "一些", "是否", "关于", "还有", "没有", "包括", "请问",
        "the", "this", "that", "how", "what", "my", "with", "project", "please", "can", "use"
    };

    public IReadOnlyList<MemoryCandidate> Recall(int id, IEnumerable<MemoryCandidate> candidates, string question)
    {
        var terms = SearchTerms(question);
        if (terms.Count == 0)
            return [];
        return candidates
            .Select(candidate => (Candidate: candidate, Score: Score(candidate.Fact, terms)))
            .Where(hit => hit.Score > 0)
            .OrderByDescending(hit => hit.Score)
            .Select(hit => hit.Candidate)
            .GroupBy(item => item.Fact.Text, StringComparer.Ordinal)
            .Select(group => group.FirstOrDefault(item => item.SourceConversationId == id) ?? group.First())
            .Take(4)
            .ToArray();
    }

    public static IEnumerable<MemoryCandidate> PrioritizeStoryState(
        int conversationId, IEnumerable<MemoryCandidate> candidates, string input)
    {
        var terms = SearchTerms(input);
        return candidates
            .Where(item => item.SourceConversationId == conversationId
                && item.Fact.Attribute.StartsWith("state:", StringComparison.Ordinal))
            .OrderByDescending(item => Score(item.Fact, terms))
            .ThenByDescending(item => item.Fact.Attribute is "state:agreement-current" or "state:plan" or "state:knowledge" or "state:presence");
    }

    public async Task<bool> ExtractAsync(Conversation conversation, int throughId, CancellationToken ct)
    {
        var id = conversation.Id;
        var cursor = store.ReadMemoryCursor(id);
        var messages = store.ReadMessages(id, cursor, throughId, limit: 4);
        var end = messages.LastOrDefault(m => m.IsAssistant);
        if (end is null)
            return false;
        var dependencies = store.ReadReplyDependencies(id);
        var eligible = messages.Where(m => m.Id <= end.Id && !m.Director && m.Sources == "[]" && !dependencies.ContainsKey(m.Id)).ToArray();
        var transcript = ChatOrchestrator.FormatTranscript(eligible);
        var existingKeys = PrioritizeStoryState(id, store.ReadMemoryCandidates(id, cursor), transcript)
            .Where(candidate => candidate.Fact.Attribute is "state:agreement-original" or "state:agreement-current"
                or "state:plan" or "state:knowledge")
            .Take(12)
            .Select(candidate => new { subject = candidate.Fact.Subject, attribute = candidate.Fact.Attribute, fact = candidate.Fact.Text })
            .ToArray();
        if (existingKeys.Length > 0)
            transcript += "\n已存事项，仅供识别主题和属性，不能作为新证据：" + JsonSerializer.Serialize(existingKeys, KeyJson);
        const bool author = true;
        var request = new ChatMessage[]
        {
            new(ChatSpeaker.System, ChatPrompts.AuthorMemory),
            new(ChatSpeaker.User, transcript)
        };
        store.ValidateContext(id, conversation.Revision, []);
        var facts = eligible.Length == 0 ? [] : Parse(await model.CompleteAsync(ChatPurpose.Memory, request, ct), eligible, author);
        ct.ThrowIfCancellationRequested();
        return store.SaveMemories(id, cursor, end.Id, facts, batch: messages.Where(m => m.Id <= end.Id).ToArray());
    }

    private static List<MemoryFact> Parse(string response, StoredMessage[] eligible, bool author)
    {
        var value = response.Trim();
        if (value.StartsWith("```", StringComparison.Ordinal) && value.EndsWith("```", StringComparison.Ordinal))
        {
            var firstLine = value.IndexOf('\n');
            if (firstLine >= 0 && firstLine < value.Length - 3)
                value = value[(firstLine + 1)..^3].Trim();
        }
        using var json = JsonDocument.Parse(value);
        var facts = new List<MemoryFact>();
        foreach (var row in json.RootElement.EnumerateArray().Take(author ? 8 : 4))
        {
            var body = row.GetProperty("text").GetString()?.Trim();
            if (body is null || body.Length is < 2 or > 180)
                continue;
            var keywords = row.GetProperty("keywords").EnumerateArray()
                .Select(item => item.GetString()?.Trim())
                .OfType<string>()
                .Where(term => term.Length is >= 2 and <= 32 && !CommonTerms.Contains(term))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(6)
                .ToArray();
            var hasEvidence = row.TryGetProperty("evidence", out var evidenceValue)
                && evidenceValue.ValueKind == JsonValueKind.Number && evidenceValue.TryGetInt32(out var evidenceId)
                && eligible.Any(message => message.Id == evidenceId);
            if (author && !hasEvidence)
                continue;
            var subject = ReadKey(row, "subject");
            var attribute = ReadKey(row, "attribute");
            if (subject.Length == 0 || attribute.Length == 0 || !hasEvidence)
                subject = attribute = "";
            facts.Add(new(body, keywords, subject, attribute, hasEvidence ? evidenceValue.GetInt32() : 0));
        }
        return facts;
    }

    private static string ReadKey(JsonElement row, string key)
    {
        if (!row.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
            return "";
        var text = value.GetString()!.Trim();
        return text.Length <= 100 ? text : "";
    }

    private static int Score(MemoryFact fact, HashSet<string> query)
    {
        var overlap = SearchTerms(fact.Text).Where(query.Contains).ToArray();
        var score = overlap.Any(term => !IsHan(term[0])) || overlap.Length >= 2 ? overlap.Length : 0;
        foreach (var keyword in fact.Keywords)
        {
            var terms = SearchTerms(keyword);
            if (terms.Count > 0 && terms.All(query.Contains))
                score += 3;
        }
        return score;
    }

    private static HashSet<string> SearchTerms(string text)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in SearchTokens().Matches(text))
        {
            var part = match.Value;
            if (IsHan(part[0]))
            {
                for (var i = 0; i < part.Length - 1; i++)
                    terms.Add(part.Substring(i, 2));
            }
            else
            {
                terms.Add(part);
            }
        }
        terms.ExceptWith(CommonTerms);
        return terms;
    }

    private static bool IsHan(char character) => character is >= '\u3400' and <= '\u9fff';

    [GeneratedRegex(@"[\u3400-\u9fff]+|[a-zA-Z0-9][a-zA-Z0-9_-]+")]
    private static partial Regex SearchTokens();
}
