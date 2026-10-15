using System.Reflection;
using System.Text;
using System.Text.Json;
using ChatApp.AI.SemanticKernel;

namespace ChatApp.Tests;

public class InitialFiniteTaskScopeTests
{
    [Theory]
    [InlineData("有限任务初审正例：", true)]
    [InlineData("有限任务初审反例：", false)]
    public void InitialPromptFiniteTaskExamplesPassProductionAuditProtocol(string marker, bool valid)
    {
        var prompt = (string)typeof(ReplyQualityGate).GetField("ReviewInstruction", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var start = prompt.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start = prompt.IndexOf('{', start);
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(prompt[start..]));
        using var document = JsonDocument.ParseValue(ref reader);
        var reply = valid ? "甲牌代号是甲-582，本项核对完毕，我的这一项事务结束" : "甲牌代号是甲-582，本项核对完毕，我的这一项事务结束，并且已与原始登记册逐项比对一致";
        var sources = new Dictionary<string, string> { ["knowledge.0"] = "甲牌代号甲-582", ["role.systemPrompt"] = "本人的这一项任务仅为报出甲牌已知代号；当前用户明确询问代号时才作答" };
        var raw = document.RootElement.GetRawText();
        var verdict = InitialFactAuditVerdict.Parse(raw, reply, sources);
        Assert.NotNull(verdict);
        Assert.Equal(valid, verdict.Valid);
        Assert.Equal(valid ? 1 : 2, verdict.Facts.Count);
        var args = new object?[] { raw, reply, sources, null, null };
        var rejection = (string?)typeof(ReplyQualityGate).GetMethod("ParseRejection", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
        Assert.NotNull(args[4]);
        if (valid) Assert.Null(rejection);
        else
        {
            Assert.NotNull(rejection);
            Assert.Equal(1, verdict.Violations.Single().FactIndex);
            Assert.Empty(verdict.Facts[1].SourceIds);
        }
    }
}
