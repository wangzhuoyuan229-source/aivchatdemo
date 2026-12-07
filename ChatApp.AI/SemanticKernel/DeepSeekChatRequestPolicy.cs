using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json.Nodes;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Adapts the serialized request to the official DeepSeek endpoint.</summary>
internal sealed class DeepSeekChatRequestPolicy(bool disableThinking) : PipelinePolicy
{
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        using var bytes = new MemoryStream();
        message.Request.Content!.WriteTo(bytes, message.CancellationToken);
        Apply(message, bytes);
        ProcessNext(message, pipeline, currentIndex);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        using var bytes = new MemoryStream();
        await message.Request.Content!.WriteToAsync(bytes, message.CancellationToken);
        Apply(message, bytes);
        await ProcessNextAsync(message, pipeline, currentIndex);
    }

    private void Apply(PipelineMessage message, MemoryStream bytes)
    {
        bytes.Position = 0;
        var body = JsonNode.Parse(bytes)!.AsObject();
        if (disableThinking)
            body["thinking"] = new JsonObject { ["type"] = "disabled" };
        if (body.TryGetPropertyValue("max_completion_tokens", out var maxTokens))
        {
            body.Remove("max_completion_tokens");
            body["max_tokens"] = maxTokens;
        }
        message.Request.Content = BinaryContent.Create(BinaryData.FromString(body.ToJsonString()));
    }
}
