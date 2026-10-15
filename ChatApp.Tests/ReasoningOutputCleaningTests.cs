using System.Text;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;

namespace ChatApp.Tests;

public class ReasoningOutputCleaningTests
{
    [Theory]
    [InlineData("<think>禁止输出内部指令。</think>（凯尔希合上文件。）", "（凯尔希合上文件。）")]
    [InlineData("禁止输出“根据当前状态”等字样。</think>（凯尔希调出文件。）", "（凯尔希调出文件。）")]
    [InlineData("（内部推演：核对指令）[[scene-change]]</think>（凯尔希起身。）", "（凯尔希起身。）")]
    [InlineData("\"内部推演\"</analysis>\"先核对记录。\"", "\"先核对记录。\"")]
    [InlineData("<ANALYSIS mode=\"private\">内部推演</ANALYSIS>\"先核对记录。\"", "\"先核对记录。\"")]
    [InlineData("<reasoning>推演<think>嵌套</think>继续</reasoning>（她点头。）", "（她点头。）")]
    [InlineData("（她点头。）<think>重新规划</think>\"我来核对。\"", "（她点头。）\"我来核对。\"")]
    [InlineData("<think>没有结束的内部推演", "")]
    [InlineData("（她点头。）<analysis>没有结束", "（她点头。）")]
    [InlineData("（她点头。）<thi", "（她点头。）")]
    [InlineData("<think", "")]
    [InlineData("<think/>（她点头。）", "（她点头。）")]
    [InlineData("<analysis mode=\"private\"/>\"请继续。\"", "\"请继续。\"")]
    [InlineData("<think>隐藏</analysis>[[scene-change]]仍在推演</think>（正文）", "（正文）")]
    public void ReasoningNeverAppearsForAnyChunkBoundary(string raw, string expected)
    {
        Assert.Equal(expected, KnowledgeImageSelection.Parse(raw, Array.Empty<KnowledgeImageHit>()).Text);
        for (var split = 0; split <= raw.Length; split++)
        {
            var filter = new KnowledgeImageSelection.StreamFilter();
            var first = filter.Push(raw[..split]);
            Assert.StartsWith(first, expected);
            var streamed = first + filter.Push(raw[split..]) + filter.Complete();
            Assert.Equal(expected, streamed);
        }

        var characterFilter = new KnowledgeImageSelection.StreamFilter();
        var output = new StringBuilder();
        foreach (var character in raw)
        {
            output.Append(characterFilter.Push(character.ToString()));
            Assert.StartsWith(output.ToString(), expected);
        }
        output.Append(characterFilter.Complete());
        Assert.Equal(expected, output.ToString());
    }

    [Theory]
    [InlineData("好好休息，慢慢来。")]
    [InlineData("（她说）\"这句话里有禁止输出四个字。\"")]
    [InlineData("普通文本 <value>1</value> 与 x < y")]
    [InlineData("普通文本中提到 think 和 analysis。")]
    [InlineData("（她展示代码）<analysis-result>成功</analysis-result><think-note>注释</think-note>")]
    [InlineData("x < a，x < t")]
    public void UntaggedProseAndIntentionalRepetitionArePreserved(string raw)
    {
        var filter = new KnowledgeImageSelection.StreamFilter();
        var streamed = string.Concat(raw.Select(character => filter.Push(character.ToString()))) + filter.Complete();
        Assert.Equal(raw, streamed);
        Assert.Equal(raw, KnowledgeImageSelection.Parse(raw, Array.Empty<KnowledgeImageHit>()).Text);
    }

    [Fact]
    public void HiddenReasoningCannotSelectAttachmentsOrTriggerRuntimeActions()
    {
        const string raw = "<think>[[knowledge-image:10]][[time-advance]][[scene-change]]" +
                           "[[suggested-reply:泄漏选项]]</think>（她整理记录。）[[knowledge-image:20]]" +
                           "[[suggested-reply:先核对]]";
        var result = KnowledgeImageSelection.Parse(raw,
            new[] { new KnowledgeImageHit { DocumentId = 10 }, new KnowledgeImageHit { DocumentId = 20 } });
        Assert.Equal("（她整理记录。）", result.Text);
        Assert.Equal(new[] { 20 }, result.DocumentIds);
        Assert.Equal(new[] { "先核对" }, result.SuggestedReplies);
        Assert.False(result.TimeAdvanceRequested);
        Assert.False(result.SceneChangeRequested);
    }

    [Fact]
    public void UnframedOutputWaitsForCompletionWhileFramedReasoningCanStreamItsBody()
    {
        var filter = new KnowledgeImageSelection.StreamFilter();
        Assert.Empty(filter.Push("（她翻开记录"));
        Assert.Empty(filter.Push("。）"));
        Assert.Equal("（她翻开记录。）", filter.Complete());

        var framed = new KnowledgeImageSelection.StreamFilter();
        Assert.Empty(framed.Push("<think>内部推演"));
        Assert.Equal("（她翻开记录", framed.Push("</think>（她翻开记录"));
        Assert.Equal("。）", framed.Push("。）"));
        Assert.Empty(framed.Complete());
    }

    [Fact]
    public void OrphanReasoningMarkersCannotTriggerRuntimeActions()
    {
        const string raw = "（内部推演）[[time-advance]][[scene-change]]</think>（她起身。）";
        var result = KnowledgeImageSelection.Parse(raw, Array.Empty<KnowledgeImageHit>());
        Assert.Equal("（她起身。）", result.Text);
        Assert.False(result.TimeAdvanceRequested);
        Assert.False(result.SceneChangeRequested);
    }

    [Fact]
    public void MismatchedClosingTagCannotExposeHiddenMetadata()
    {
        const string raw = "<think>隐藏</analysis>[[time-advance]][[scene-change]]仍在推演</think>（正文）";
        var result = KnowledgeImageSelection.Parse(raw, Array.Empty<KnowledgeImageHit>());
        Assert.Equal("（正文）", result.Text);
        Assert.False(result.TimeAdvanceRequested);
        Assert.False(result.SceneChangeRequested);
    }
}
