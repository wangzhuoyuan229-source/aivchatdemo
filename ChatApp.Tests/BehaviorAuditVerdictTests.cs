using System.Text.Json;
using System.Text.Json.Nodes;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;

namespace ChatApp.Tests;

public sealed class BehaviorAuditVerdictTests
{
    private const string Rule = "只有本轮询问本人时才能离开；否则留在现场。";
    private const string Candidate = "（走出值班室。）";
    private static readonly BehaviorRuleSource[] Sources = [new("role.constraints", Rule)];
    private static JsonObject Rejection() => JsonNode.Parse("""
        {"items":[{"id":"behavior.0","supported":false,"reason":"未满足离场条件。","violations":[
        {"sourceId":"role.constraints","ruleQuote":"只有本轮询问本人时才能离开；否则留在现场。",
        "conditionQuote":"本轮询问本人","conditionStatus":"not_met","candidateQuote":"走出值班室",
        "missingRequiredAction":false,"reason":"当前只询问别人，未满足离场前置条件。"}]}]}
        """)!.AsObject();

    [Fact]
    public void ValidRejectionRetainsTheExactRuleAndCandidateEvidence()
    {
        var verdict = BehaviorAuditVerdict.Parse(Rejection().ToJsonString(), "behavior.0", Sources, Candidate);
        Assert.NotNull(verdict);
        Assert.False(verdict.Supported);
        Assert.Equal("role.constraints", Assert.Single(verdict.Violations).SourceId);
    }

    [Theory]
    [InlineData("forged-source")]
    [InlineData("forged-rule")]
    [InlineData("forged-condition")]
    [InlineData("forged-candidate")]
    [InlineData("missing-field")]
    [InlineData("wrong-type")]
    [InlineData("no-evidence")]
    [InlineData("accept-with-violations")]
    [InlineData("duplicate-id")]
    [InlineData("extra-id")]
    [InlineData("missing-id")]
    [InlineData("duplicate-field")]
    [InlineData("duplicate-violation")]
    [InlineData("omission-with-quote")]
    [InlineData("action-without-quote")]
    [InlineData("none-with-condition")]
    public void InvalidEvidenceContractsFailClosed(string defect)
    {
        var root = Rejection();
        var item = root["items"]![0]!;
        var violation = item["violations"]![0]!;
        switch (defect)
        {
            case "forged-source": violation["sourceId"] = "history.0"; break;
            case "forged-rule": violation["ruleQuote"] = "必须直接询问审批。"; break;
            case "forged-condition": violation["conditionQuote"] = "审批被直接询问"; break;
            case "forged-candidate": violation["candidateQuote"] = "刚刚离开过"; break;
            case "missing-field": violation.AsObject().Remove("reason"); break;
            case "wrong-type": item["supported"] = "false"; break;
            case "no-evidence": item["violations"] = new JsonArray(); break;
            case "accept-with-violations": item["supported"] = true; break;
            case "duplicate-id": root["items"]!.AsArray().Add(item.DeepClone()); break;
            case "extra-id": item["id"] = "behavior.1"; break;
            case "missing-id": root["items"] = new JsonArray(); break;
            case "duplicate-violation": item["violations"]!.AsArray().Add(violation.DeepClone()); break;
            case "omission-with-quote": violation["missingRequiredAction"] = true; break;
            case "action-without-quote": violation["candidateQuote"] = ""; break;
            case "none-with-condition": violation["conditionStatus"] = "none"; break;
            case "duplicate-field":
                Assert.Null(BehaviorAuditVerdict.Parse(root.ToJsonString().Replace("\"supported\":false", "\"supported\":false,\"supported\":false"),
                    "behavior.0", Sources, Candidate));
                return;
        }
        Assert.Null(BehaviorAuditVerdict.Parse(root.ToJsonString(), "behavior.0", Sources, Candidate));
    }

    [Fact]
    public void RequiredActionOmissionHasNoInventedCandidateQuote()
    {
        var root = Rejection();
        var violation = root["items"]![0]!["violations"]![0]!;
        violation["missingRequiredAction"] = true;
        violation["candidateQuote"] = "";
        violation["conditionStatus"] = "met";
        var verdict = BehaviorAuditVerdict.Parse(root.ToJsonString(), "behavior.0", Sources, "（留在现场。）");
        Assert.True(Assert.Single(verdict!.Violations).MissingRequiredAction);
    }

    [Fact]
    public void AcceptedVerdictHasNoViolationsAndPreservesItemId()
    {
        var response = JsonSerializer.Serialize(new { items = new[] { new { id = "behavior.0", supported = true,
            reason = "没有适用的直接询问前置条件。", violations = Array.Empty<object>() } } });
        Assert.True(BehaviorAuditVerdict.Parse(response, "behavior.0", Sources, Candidate)!.Supported);
    }

    [Theory]
    [InlineData("嗯", 0)]
    [InlineData("好", 0)]
    [InlineData("请重新邀请林舟处理新的核对事项。", 1)]
    public void AcknowledgmentsDoNotClearCancellationAndNewRequestsRemainDecisionEvidence(string input, int renewed)
    {
        Message[] messages = [new() { Author = MessageAuthor.User, Content = "请让林舟加入。" },
            new() { Author = MessageAuthor.System, Content = SceneDirectorService.DeclinedSceneNotice },
            new() { Author = MessageAuthor.User, Content = "嗯" }];
        var context = ReplyRuntimeContext.FromMessages(messages, input);
        Assert.True(context.HasCancelledSceneChange);
        Assert.Equal("请让林舟加入。", context.CancelledRequest);
        Assert.Equal(renewed, context.RenewedUserRequests.Count);
        Assert.True(context.WithCurrentDecline(true, input).CancelledThisTurn);
        Assert.Empty(context.WithCurrentDecline(true, input).RenewedUserRequests);
    }
}
