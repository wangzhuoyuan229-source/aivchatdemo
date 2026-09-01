using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;

namespace ChatApp.Tests;

public class KnowledgeImageSelectionTests
{
    private static readonly KnowledgeImageHit[] Candidates =
    [
        new() { DocumentId = 10, Title = "A" },
        new() { DocumentId = 20, Title = "B" },
        new() { DocumentId = 30, Title = "C" },
        new() { DocumentId = 40, Title = "D" }
    ];

    [Fact]
    public void SelectionRejectsUnknownDeduplicatesAndLimitsToThree()
    {
        var result = KnowledgeImageSelection.Parse(
            "回答[[knowledge-image:10]][[knowledge-image:999]][[knowledge-image:10]]" +
            "[[knowledge-image:20]][[knowledge-image:30]][[knowledge-image:40]]",
            Candidates);

        Assert.Equal("回答", result.Text);
        Assert.Equal(new[] { 10, 20, 30 }, result.DocumentIds);
    }

    [Fact]
    public void StreamFilterHidesMarkerSplitAcrossChunks()
    {
        var filter = new KnowledgeImageSelection.StreamFilter();
        var visible = filter.Push("这是回") +
                      filter.Push("复[[know") +
                      filter.Push("ledge-image:10]]尾声") +
                      filter.Complete();

        Assert.Equal("这是回复尾声", visible);
        Assert.DoesNotContain("knowledge-image", visible);
    }

    [Fact]
    public void SuggestedRepliesAreHiddenParsedDeduplicatedAndLimited()
    {
        var raw = "你想先做什么？" +
                  "[[suggested-reply:先去检查]][[suggested-reply:问清楚情况]]" +
                  "[[suggested-reply:先去检查]][[suggested-reply:暂时观察]][[suggested-reply:离开这里]]";

        var result = KnowledgeImageSelection.Parse(raw, Candidates);

        Assert.Equal("你想先做什么？", result.Text);
        Assert.Equal(new[] { "先去检查", "问清楚情况", "暂时观察" }, result.SuggestedReplies);
    }

    [Fact]
    public void StreamFilterHidesSuggestedReplyMarkerSplitAcrossChunks()
    {
        var filter = new KnowledgeImageSelection.StreamFilter();
        var visible = filter.Push("你想怎么做？[[sug") +
                      filter.Push("gested-reply:先看看]]") +
                      filter.Complete();

        Assert.Equal("你想怎么做？", visible);
        Assert.DoesNotContain("suggested-reply", visible);
    }

    [Fact]
    public void RuntimeMarkersAreParsedAndNeverReachVisibleStream()
    {
        var raw = "她合上最后一份文件，窗外已经入夜。[[time-advance]][[scene-change:食堂]]";
        var result = KnowledgeImageSelection.Parse(raw, Candidates);
        var filter = new KnowledgeImageSelection.StreamFilter();
        var visible = filter.Push("她合上最后一份文件[[time-") +
                      filter.Push("advance]]，准备离开。[[scene-change:食堂]]") +
                      filter.Complete();

        Assert.True(result.TimeAdvanceRequested);
        Assert.True(result.SceneChangeRequested);
        Assert.Equal("她合上最后一份文件，窗外已经入夜。", result.Text);
        Assert.Equal("她合上最后一份文件，准备离开。", visible);
        Assert.DoesNotContain("time-advance", visible);
        Assert.DoesNotContain("scene-change", visible);
    }

    [Fact]
    public void SuggestedRepliesAcceptChineseAndUnderscoreVariants()
    {
        var raw = "需要你决定。" +
                  "[[suggested_reply:先等等]][[建议回复：马上出发]][[建议回复:先观察]]";

        var result = KnowledgeImageSelection.Parse(raw, Candidates);

        Assert.Equal("需要你决定。", result.Text);
        Assert.Equal(new[] { "先等等", "马上出发", "先观察" }, result.SuggestedReplies);
    }

    [Fact]
    public void PromptProvidesMetadataButNotOriginalImageBytes()
    {
        var prompt = ChatOrchestrator.BuildSystemPrompt(
            new Role { Name = "角色" },
            Array.Empty<VectorSearchHit>(),
            new KnowledgeRetrievalResult { Status = KnowledgeRetrievalStatus.Found, ImageHits = Candidates },
            Candidates);

        Assert.Contains("图片ID=10", prompt);
        Assert.Contains("0—3", prompt);
        Assert.Contains("[[knowledge-image:图片ID]]", prompt);
    }
}
