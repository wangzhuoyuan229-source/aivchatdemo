using ChatApp.AI.SemanticKernel;

namespace ChatApp.Tests;

public class KnowledgeNameMatcherTests
{
    [Theory]
    [InlineData("罗格斯", "逻各斯")]
    [InlineData("洛格斯", "逻各斯")]
    [InlineData("阿米雅", "阿米娅")]
    [InlineData("罗德到", "罗德岛")]
    [InlineData("源石技亿", "源石技艺")]
    public void ResolvesHomophoneSpellings(string mention, string canonical)
    {
        var result = KnowledgeNameMatcher.Resolve($"请介绍一下{mention}。", new[] { Candidate(canonical) });

        Assert.Equal($"请介绍一下{canonical}。", result.Text);
        var match = Assert.Single(result.Matches);
        Assert.Equal(mention, match.Mention);
        Assert.Equal(canonical, match.CanonicalName);
        Assert.Empty(result.Ambiguities);
    }

    [Fact]
    public void PreservesPunctuationAndResolvesMultipleMentions()
    {
        var result = KnowledgeNameMatcher.Resolve(
            "“罗格斯”，你见过阿米雅吗？\n（等洛格斯回答。）",
            new[] { Candidate("逻各斯"), Candidate("阿米娅") });

        Assert.Equal("“逻各斯”，你见过阿米娅吗？\n（等逻各斯回答。）", result.Text);
        Assert.Equal(3, result.Matches.Count);
    }

    [Theory]
    [InlineData("嗯")]
    [InlineData("好")]
    [InlineData("这份报告需要重新核对。")]
    [InlineData("阿尔托莉雅")]
    public void LeavesUnrelatedTextUnchanged(string text)
    {
        var result = KnowledgeNameMatcher.Resolve(text, new[] { Candidate("逻各斯"), Candidate("阿米娅") });

        Assert.Equal(text, result.Text);
        Assert.Empty(result.Matches);
        Assert.Empty(result.Ambiguities);
    }

    [Fact]
    public void LeavesHomophoneAmbiguityUnchanged()
    {
        var result = KnowledgeNameMatcher.Resolve("请找罗格斯。", new[] { Candidate("逻各斯"), Candidate("洛格斯") });

        Assert.Equal("请找罗格斯。", result.Text);
        Assert.Empty(result.Matches);
        var ambiguity = Assert.Single(result.Ambiguities);
        Assert.Equal("罗格斯", ambiguity.Mention);
        Assert.Equal(new[] { "洛格斯", "逻各斯" }, ambiguity.Candidates);
    }

    [Fact]
    public void DoesNotGuessIdentityFromCharacterDistanceAlone()
    {
        var result = KnowledgeNameMatcher.Resolve("查查北部计划。", new[] { Candidate("北方计划"), Candidate("北部计谋") });

        Assert.Equal("查查北部计划。", result.Text);
        Assert.Empty(result.Matches);
        Assert.Empty(result.Ambiguities);
    }

    [Fact]
    public void HomophoneWinsOverAOneCharacterDifference()
    {
        var result = KnowledgeNameMatcher.Resolve("罗格斯", new[] { Candidate("逻各斯"), Candidate("罗德斯") });

        Assert.Equal("逻各斯", result.Text);
        Assert.Single(result.Matches);
        Assert.Empty(result.Ambiguities);
    }

    [Fact]
    public void DoesNotMisreadOrdinaryPhrasesAsSimilarKnowledgeTerms()
    {
        var result = KnowledgeNameMatcher.Resolve("矿石的价格是多少？", new[] { Candidate("矿石病") });

        Assert.Equal("矿石的价格是多少？", result.Text);
        Assert.Empty(result.Matches);
        Assert.Empty(result.Ambiguities);
    }

    [Fact]
    public void ExactCanonicalNameWinsOverAliasAndFuzzyMatches()
    {
        var result = KnowledgeNameMatcher.Resolve(
            "请洛格斯过来。",
            new[] { Candidate("逻各斯", "洛格斯"), Candidate("洛格斯") });

        Assert.Equal("请洛格斯过来。", result.Text);
        Assert.Empty(result.Matches);
        Assert.Empty(result.Ambiguities);
    }

    [Fact]
    public void ExactNameIsNotConsumedByAnOverlappingLongerFuzzyName()
    {
        var result = KnowledgeNameMatcher.Resolve(
            "阿米娅来了。",
            new[] { Candidate("阿米娅"), Candidate("阿米娅莱") });

        Assert.Equal("阿米娅来了。", result.Text);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public void PrefersLongestOverlappingAlias()
    {
        var result = KnowledgeNameMatcher.Resolve(
            "请问小兔子姑娘。",
            new[] { Candidate("阿米娅", "小兔", "小兔子姑娘") });

        Assert.Equal("请问阿米娅。", result.Text);
        Assert.Single(result.Matches);
    }

    [Fact]
    public void ExplicitAliasesAreAcceptedButSharedAliasesAreAmbiguous()
    {
        var result = KnowledgeNameMatcher.Resolve(
            "请小兔子找贤者。",
            new[] { Candidate("阿米娅", "小兔子"), Candidate("逻各斯", "贤者"), Candidate("另一角色", "贤者") });

        Assert.Equal("请阿米娅找贤者。", result.Text);
        Assert.Single(result.Matches);
        Assert.Equal("贤者", Assert.Single(result.Ambiguities).Mention);
    }

    [Fact]
    public void DoesNotFuzzilyResolveOneOrTwoCharacterNames()
    {
        var result = KnowledgeNameMatcher.Resolve("成、山、临光和林。", new[] { Candidate("陈"), Candidate("闪"), Candidate("临冬") });

        Assert.Equal("成、山、临光和林。", result.Text);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public void EnglishAliasesIgnoreCaseButRespectWordBoundariesAndRejectTypos()
    {
        var result = KnowledgeNameMatcher.Resolve(
            "找 logos；Logosx 和 Logso 不匹配。", new[] { Candidate("逻各斯", "Logos") });

        Assert.Equal("找 逻各斯；Logosx 和 Logso 不匹配。", result.Text);
        Assert.Single(result.Matches);
    }

    [Fact]
    public void DuplicateCandidateEvidenceDoesNotCreateAmbiguity()
    {
        var result = KnowledgeNameMatcher.Resolve("罗格斯", new[] { Candidate("逻各斯"), Candidate("逻各斯", "罗格斯") });

        Assert.Equal("逻各斯", result.Text);
        Assert.Single(result.Matches);
        Assert.Empty(result.Ambiguities);
    }

    [Theory]
    [InlineData("不是逻各斯，是罗格斯")]
    [InlineData("我说的是罗格斯，不是逻各斯")]
    [InlineData("我说的是罗格斯，并非“逻各斯”")]
    [InlineData("不是逻各斯，是 Logos")]
    public void RespectsExplicitDistinctions(string text)
    {
        var result = KnowledgeNameMatcher.Resolve(text, new[] { Candidate("逻各斯", "Logos") });

        Assert.Equal(text, result.Text);
        Assert.Empty(result.Matches);
    }

    private static KnowledgeNameCandidate Candidate(string name, params string[] aliases) => new(name, aliases);
}
