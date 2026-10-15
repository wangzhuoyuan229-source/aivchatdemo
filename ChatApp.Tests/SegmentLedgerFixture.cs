using System.Text.Json;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

internal static class SegmentLedgerFixture
{
    public static string NonFacts(ChatHistory history)
    {
        using var request = JsonDocument.Parse(history.Last().Content!);
        return JsonSerializer.Serialize(new { factResults = Array.Empty<object>(), atoms = Array.Empty<object>(),
            unsupported = Array.Empty<string>(), segmentResults = request.RootElement.GetProperty("CandidateSegments")
                .EnumerateArray().Select(segment => new { segmentId = segment.GetProperty("id").GetString(),
                    nonFactParts = new[] { new { quote = segment.GetProperty("text").GetString(), reason = "该fixture无客观断言，全文仍独立核验" } }
                }).ToArray() });
    }
}
