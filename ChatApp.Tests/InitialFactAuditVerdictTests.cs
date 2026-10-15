using ChatApp.AI.SemanticKernel;

namespace ChatApp.Tests;

public sealed class InitialFactAuditVerdictTests
{
    private static readonly Dictionary<string, string> Sources = new() { ["knowledge.0"] = "编号A。" };
    [Theory]
    [InlineData("{\"facts\":[],\"violations\":[\"不允许离场\"],\"valid\":false}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[]}],\"violations\":[{\"reason\":\"错误\"}],\"valid\":false}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[]}],\"violations\":[{\"factIndex\":0,\"reason\":\"错误\"},{\"factIndex\":0,\"reason\":\"重复\"}],\"valid\":false}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[]}],\"violations\":[{\"factIndex\":1,\"reason\":\"越界\"}],\"valid\":false}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号B\",\"sourceIds\":[]}],\"violations\":[{\"factIndex\":0,\"reason\":\"伪造引用\"}],\"valid\":false}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[]}],\"violations\":[{\"factIndex\":\"0\",\"reason\":\"错误类型\"}],\"valid\":false}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[]}],\"violations\":[],\"valid\":false}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[]}],\"violations\":[{\"factIndex\":0,\"reason\":\"冲突\"}],\"valid\":true}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[]}],\"violations\":[{\"factIndex\":0,\"reason\":\"\"}],\"valid\":false}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[\"forged\"]}],\"violations\":[],\"valid\":true}")]
    [InlineData("{\"facts\":[{\"claim\":\"编号A\",\"sourceIds\":[]},{\"claim\":\"编号A\",\"sourceIds\":[]}],\"violations\":[{\"factIndex\":0,\"reason\":\"漏项\"}],\"valid\":false}")]
    public void InvalidProtocolCannotProduceVerdict(string raw) =>
        Assert.Null(InitialFactAuditVerdict.Parse(raw, "“编号A。”", Sources));

    [Fact]
    public void PureProposalCanHaveNoFacts() => Assert.True(InitialFactAuditVerdict.Parse(
        "{\"facts\":[],\"violations\":[],\"valid\":true}", "“我们三个可以先谈分工。”", Sources)!.Valid);

    [Fact]
    public void ProposalWordingDoesNotOverrideValidRejection() => Assert.False(InitialFactAuditVerdict.Parse(
        "{\"facts\":[{\"claim\":\"我们按既定签字流程先谈分工\",\"sourceIds\":[]}],\"violations\":[{\"factIndex\":0,\"reason\":\"流程未建立\"}],\"valid\":false}",
        "“我们按既定签字流程先谈分工。”", Sources)!.Valid);

    [Fact]
    public void SupportedSourceStillAllowsRelationRejection()
    {
        var result = InitialFactAuditVerdict.Parse("""{"facts":[{"claim":"编号A","sourceIds":["knowledge.0"]}],"violations":[{"factIndex":0,"reason":"引用未支持此对象关系"}],"valid":false}""", "“编号A。”", Sources);
        Assert.NotNull(result);
        Assert.False(result.Valid);
        Assert.Equal(0, Assert.Single(result.Violations).FactIndex);
    }
}
