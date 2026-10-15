using System.Text.Json;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

internal static class BehaviorVerdictFixture
{
    public static string Accept(ChatHistory history)
    {
        using var payload = JsonDocument.Parse(history.Last().Content!);
        return JsonSerializer.Serialize(new { items = payload.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => ForItem(item, true, "未违反适用规则。")).ToArray() });
    }

    public static object ForItem(JsonElement item, bool supported, string reason)
    {
        var id = item.GetProperty("Id").GetString();
        if (item.GetProperty("Kind").GetString() == "candidate_coverage")
            return new { id, supported, reason, violations = supported ? Array.Empty<object>() :
                [new { kind = "missing_objective_relation", candidateQuote = item.GetProperty("CandidateReply").GetString(), reason }] };
        if (item.GetProperty("Kind").GetString() != "behavior") return new { id, supported, reason };
        var source = item.GetProperty("RuleSources")[0];
        return new { id, supported, reason, violations = supported ? Array.Empty<object>() :
            [new { sourceId = source.GetProperty("Id").GetString(), ruleQuote = source.GetProperty("Content").GetString(),
                conditionQuote = "", conditionStatus = "none", candidateQuote = item.GetProperty("CandidateReply").GetString(),
                missingRequiredAction = false, reason }] };
    }
}
