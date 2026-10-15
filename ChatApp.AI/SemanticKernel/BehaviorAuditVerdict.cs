using System.Text.Json;

namespace ChatApp.AI.SemanticKernel;

internal sealed record BehaviorRuleSource(string Id, string Content);
internal sealed record BehaviorViolation(string SourceId, string RuleQuote, string ConditionQuote,
    string ConditionStatus, string CandidateQuote, bool MissingRequiredAction, string Reason);
internal sealed record BehaviorAuditVerdict(string Id, bool Supported, string Reason,
    IReadOnlyList<BehaviorViolation> Violations)
{
    // Validate the evidence contract, not the model's interpretation of natural language.
    public static BehaviorAuditVerdict? Parse(string? content, string expectedId,
        IReadOnlyList<BehaviorRuleSource> sources, string candidate)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (!HasFields(root, "items") || root.GetProperty("items").ValueKind != JsonValueKind.Array ||
                root.GetProperty("items").GetArrayLength() != 1) return null;
            var item = root.GetProperty("items")[0];
            if (!HasFields(item, "id", "supported", "reason", "violations") ||
                !Text(item, "id", out var id) || id != expectedId ||
                !Boolean(item, "supported", out var supported) || !Text(item, "reason", out var reason) ||
                item.GetProperty("violations").ValueKind != JsonValueKind.Array) return null;
            var entries = item.GetProperty("violations");
            if (supported ? entries.GetArrayLength() != 0 : entries.GetArrayLength() is < 1 or > 8) return null;
            var violations = new List<BehaviorViolation>();
            foreach (var entry in entries.EnumerateArray())
            {
                if (!HasFields(entry, "sourceId", "ruleQuote", "conditionQuote", "conditionStatus",
                        "candidateQuote", "missingRequiredAction", "reason") ||
                    !Text(entry, "sourceId", out var sourceId) || !Text(entry, "ruleQuote", out var ruleQuote) ||
                    !Text(entry, "conditionQuote", out var conditionQuote, allowEmpty: true) ||
                    !Text(entry, "conditionStatus", out var conditionStatus) ||
                    !Text(entry, "candidateQuote", out var candidateQuote, allowEmpty: true) ||
                    !Boolean(entry, "missingRequiredAction", out var missing) || !Text(entry, "reason", out var detail)) return null;
                var source = sources.SingleOrDefault(source => source.Id == sourceId);
                if (source is null || !source.Content.Contains(ruleQuote, StringComparison.Ordinal)) return null;
                if (conditionStatus == "none")
                {
                    if (conditionQuote.Length != 0) return null;
                }
                else if (conditionStatus is not ("met" or "not_met") || string.IsNullOrWhiteSpace(conditionQuote) ||
                         !ruleQuote.Contains(conditionQuote, StringComparison.Ordinal)) return null;
                if (missing ? candidateQuote.Length != 0 : string.IsNullOrWhiteSpace(candidateQuote) ||
                    !candidate.Contains(candidateQuote, StringComparison.Ordinal)) return null;
                var violation = new BehaviorViolation(sourceId, ruleQuote, conditionQuote, conditionStatus,
                    candidateQuote, missing, detail);
                if (violations.Contains(violation)) return null;
                violations.Add(violation);
            }
            return new(id, supported, reason, violations);
        }
        catch (JsonException) { return null; }
    }

    private static bool HasFields(JsonElement value, params string[] fields) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == fields.Length &&
        fields.All(field => value.TryGetProperty(field, out _));

    private static bool Text(JsonElement value, string name, out string text, bool allowEmpty = false)
    {
        var element = value.GetProperty(name);
        text = element.ValueKind == JsonValueKind.String ? element.GetString()! : "";
        return element.ValueKind == JsonValueKind.String && (allowEmpty || !string.IsNullOrWhiteSpace(text));
    }

    private static bool Boolean(JsonElement value, string name, out bool result)
    {
        var element = value.GetProperty(name);
        result = element.ValueKind == JsonValueKind.True;
        return element.ValueKind is JsonValueKind.True or JsonValueKind.False;
    }
}
