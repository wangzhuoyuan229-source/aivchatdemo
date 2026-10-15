using System.Text.Json;

namespace ChatApp.AI.SemanticKernel;

internal sealed record InitialAuditFact(string Claim, IReadOnlyList<string> SourceIds);
internal sealed record InitialFactViolation(int FactIndex, string Reason);
internal sealed record InitialFactAuditVerdict(bool Valid, IReadOnlyList<InitialAuditFact> Facts,
    IReadOnlyList<InitialFactViolation> Violations)
{
    internal static InitialFactAuditVerdict? Parse(string? raw, string candidate,
        IReadOnlyDictionary<string, string> sources)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (!Fields(root, "facts", "violations", "valid") ||
                root.GetProperty("valid").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                root.GetProperty("facts").ValueKind != JsonValueKind.Array ||
                root.GetProperty("violations").ValueKind != JsonValueKind.Array) return null;
            var facts = new List<InitialAuditFact>();
            foreach (var fact in root.GetProperty("facts").EnumerateArray())
            {
                if (!Fields(fact, "claim", "sourceIds") || !Text(fact.GetProperty("claim")) ||
                    fact.GetProperty("sourceIds").ValueKind != JsonValueKind.Array) return null;
                var claim = fact.GetProperty("claim").GetString()!;
                if (!candidate.Contains(claim, StringComparison.Ordinal)) return null;
                var ids = new List<string>();
                foreach (var id in fact.GetProperty("sourceIds").EnumerateArray())
                {
                    if (!Text(id) || !sources.ContainsKey(id.GetString()!) || ids.Contains(id.GetString()!)) return null;
                    ids.Add(id.GetString()!);
                }
                facts.Add(new(claim, ids));
            }
            var violations = new List<InitialFactViolation>();
            var indices = new HashSet<int>();
            foreach (var violation in root.GetProperty("violations").EnumerateArray())
            {
                if (!Fields(violation, "factIndex", "reason") || !Text(violation.GetProperty("reason")) ||
                    violation.GetProperty("factIndex").ValueKind != JsonValueKind.Number ||
                    !violation.GetProperty("factIndex").TryGetInt32(out var index) ||
                    index < 0 || index >= facts.Count || !indices.Add(index)) return null;
                violations.Add(new(index, violation.GetProperty("reason").GetString()!));
            }
            var valid = root.GetProperty("valid").GetBoolean();
            if (valid ? violations.Count != 0 || facts.Any(fact => fact.SourceIds.Count == 0)
                : violations.Count == 0 || facts.Where((fact, index) => fact.SourceIds.Count == 0 && !indices.Contains(index)).Any()) return null;
            return new(valid, facts, violations);
        }
        catch (JsonException) { return null; }
    }

    private static bool Text(JsonElement value) => value.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(value.GetString());
    private static bool Fields(JsonElement value, params string[] names) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().Select(property => property.Name).Order().SequenceEqual(names.Order());
}
