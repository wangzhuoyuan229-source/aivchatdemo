using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;

namespace ChatApp.Tests;

public class ControlMarkerCleaningTests
{
    [Theory]
    [InlineData("[[suggested-reply:继续整理")]
    [InlineData("[[suggested-reply")]
    [InlineData("[[suggested_")]
    [InlineData("[[建议回复：先等等")]
    [InlineData("[[time-advance")]
    [InlineData("[[scene-change")]
    [InlineData("[[knowledge-image:10")]
    public void TruncatedMarkersAreHiddenForEveryStreamSplitAndFinalParse(string marker)
    {
        var raw = "角色合上文件。" + marker;
        var parsed = KnowledgeImageSelection.Parse(raw, Array.Empty<KnowledgeImageHit>());
        Assert.Equal("角色合上文件。", parsed.Text);
        Assert.False(parsed.TimeAdvanceRequested);
        Assert.False(parsed.SceneChangeRequested);
        Assert.Empty(parsed.SuggestedReplies);

        for (var split = 0; split <= raw.Length; split++)
        {
            var filter = new KnowledgeImageSelection.StreamFilter();
            var streamed = filter.Push(raw[..split]) + filter.Push(raw[split..]) + filter.Complete();
            Assert.Equal(parsed.Text, streamed);
        }
    }

    [Fact]
    public void LiteralBracketsAndCompleteMarkerMetadataArePreserved()
    {
        const string raw = "备注[[普通文字]]与数组[。[[time-advance]][[suggested-reply:先核对]]";
        var parsed = KnowledgeImageSelection.Parse(raw, Array.Empty<KnowledgeImageHit>());

        Assert.Equal("备注[[普通文字]]与数组[。", parsed.Text);
        Assert.True(parsed.TimeAdvanceRequested);
        Assert.Equal(new[] { "先核对" }, parsed.SuggestedReplies);
    }
}
