using ChatApp.Core.Models;

namespace ChatApp.AI.SemanticKernel;

internal static class KnowledgeNameClarification
{
    public static string? Create(KnowledgeRetrievalResult knowledge)
    {
        var questions = new List<string>();
        foreach (var ambiguity in knowledge.NameResolution.Ambiguities
                     .DistinctBy(item => item.Mention, StringComparer.OrdinalIgnoreCase))
        {
            var candidates = ambiguity.Candidates
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => $"「{name}」")
                .ToList();
            if (candidates.Count < 2) continue;
            var choices = string.Join('、', candidates.Take(candidates.Count - 1)) + "还是" + candidates[^1];
            questions.Add($"\"你说的「{ambiguity.Mention}」是指{choices}？\"");
        }
        return questions.Count > 0 ? string.Join('\n', questions) : null;
    }
}
