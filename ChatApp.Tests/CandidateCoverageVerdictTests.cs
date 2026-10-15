using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatApp.AI.SemanticKernel;

namespace ChatApp.Tests;

public sealed class CandidateCoverageVerdictTests
{
    private const string Candidate = "我负责核对甲牌，甲牌代号甲-582。";
    private const string Duty = "我负责核对甲牌";
    private static JsonElement Request => JsonSerializer.SerializeToElement(new
    {
        Id = "candidate.coverage", CandidateReply = Candidate,
        NonObjectiveQuoteClaims = new[] { new { SegmentId = "segment.0", SegmentText = Candidate, Quote = Duty } }
    });
    private static JsonObject Verdict(string kind, bool accepted = false)
    {
        var violation = kind == "missing_objective_relation"
            ? JsonNode.Parse("{\"kind\":\"missing_objective_relation\",\"candidateQuote\":\"我负责核对甲牌\",\"reason\":\"候选职责未入账\"}")!
            : JsonNode.Parse("{\"kind\":\"nonobjective_misclassification\",\"segmentId\":\"segment.0\",\"quote\":\"我负责核对甲牌\",\"reason\":\"客观职责不能标非事实\"}")!;
        return new JsonObject { ["items"] = new JsonArray(new JsonObject { ["id"] = "candidate.coverage", ["supported"] = accepted,
            ["reason"] = "本项核验", ["violations"] = accepted ? new JsonArray() : new JsonArray(violation) }) };
    }
    private static (ReplyQualityStatus Status, string? Reason) Parse(JsonNode raw)
    {
        var method = typeof(ReplyQualityGate).GetMethod("ParseCandidateCoverageRejection", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        object?[] args = [raw.ToJsonString(), Request, null];
        var reason = (string?)method.Invoke(null, args);
        return ((ReplyQualityStatus)args[2]!, reason);
    }

    [Theory]
    [InlineData("missing_objective_relation")]
    [InlineData("nonobjective_misclassification")]
    public void CandidateCoverageNativeBranchesAndAcceptedBaselineUseProductionParser(string kind)
    {
        var accepted = Parse(Verdict(kind, true));
        Assert.Equal(ReplyQualityStatus.Accepted, accepted.Status);
        Assert.Null(accepted.Reason);
        var rejected = Parse(Verdict(kind));
        Assert.Equal(ReplyQualityStatus.SemanticReject, rejected.Status);
        Assert.Contains(kind == "missing_objective_relation" ? "职责未入账" : "不能标非事实", rejected.Reason);
    }

    [Fact]
    public void CandidateCoveragePromptAcceptedExampleUsesProductionParser()
    {
        var prompt = (string)typeof(ReplyQualityGate).GetField("CandidateCoverageInstruction", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        var raw = prompt[(prompt.LastIndexOf("{\"items\":", StringComparison.Ordinal))..].TrimEnd('。');
        var root = JsonNode.Parse(raw)!;
        root["items"]![0]!["id"] = "candidate.coverage";
        var result = Parse(root);
        Assert.Equal(ReplyQualityStatus.Accepted, result.Status);
        Assert.Null(result.Reason);
    }

    [Theory]
    [InlineData("old-wire")]
    [InlineData("wrong-id")]
    [InlineData("duplicate-id")]
    [InlineData("extra-root")]
    [InlineData("extra-item")]
    [InlineData("unknown-branch")]
    [InlineData("branch-extra")]
    [InlineData("branch-cross")]
    [InlineData("true-with-violations")]
    [InlineData("false-empty")]
    [InlineData("null-quote")]
    [InlineData("empty-quote")]
    [InlineData("source-only")]
    [InlineData("wrong-segment")]
    [InlineData("body-but-not-projection")]
    [InlineData("duplicate-violation")]
    [InlineData("second-invalid")]
    [InlineData("empty-reason")]
    [InlineData("numeric-reason")]
    [InlineData("null-violations")]
    public void CandidateCoverageInvalidAnchorsNeverReturnPartialSemanticRejection(string fault)
    {
        var classification = fault is "wrong-segment" or "body-but-not-projection" or "branch-cross";
        var baseline = Verdict(classification ? "nonobjective_misclassification" : "missing_objective_relation");
        Assert.Equal(ReplyQualityStatus.SemanticReject, Parse(baseline).Status);
        var root = baseline.DeepClone(); var item = root["items"]![0]!; var violations = item["violations"]!.AsArray();var first = violations[0]!;
        switch (fault)
        {
            case "old-wire":item.AsObject().Remove("violations");break;
            case "wrong-id":item["id"]="unknown";break;
            case "duplicate-id":root["items"]!.AsArray().Add(item.DeepClone());break;
            case "extra-root":root["extra"]=true;break;
            case "extra-item":item["Kind"]="candidate_coverage";break;
            case "unknown-branch":first["kind"]="unknown";break;
            case "branch-extra":first["extra"]=true;break;
            case "branch-cross":first["candidateQuote"]=Duty;break;
            case "true-with-violations":item["supported"]=true;break;
            case "false-empty":violations.Clear();break;
            case "null-quote":first["candidateQuote"]=null;break;
            case "empty-quote":first["candidateQuote"]=" ";break;
            case "source-only":first["candidateQuote"]="许禾负责核对甲牌";break;
            case "wrong-segment":first["segmentId"]="segment.1";break;
            case "body-but-not-projection":first["quote"]="甲牌代号甲-582";break;
            case "duplicate-violation":violations.Add(first.DeepClone());break;
            case "second-invalid":var bad=first.DeepClone();bad["candidateQuote"]="来源独有关系";violations.Add(bad);break;
            case "empty-reason":first["reason"]=" ";break;
            case "numeric-reason":item["reason"]=1;break;
            case "null-violations":item["violations"]=null;break;
        }
        var result = Parse(root);
        Assert.Equal(ReplyQualityStatus.Unavailable, result.Status);
        Assert.Contains("暂时不可用", result.Reason);
        Assert.DoesNotContain("职责未入账", result.Reason);
    }
}
