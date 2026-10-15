using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json.Nodes;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Adapts serialized OpenAI options to the documented SiliconFlow request fields.</summary>
internal sealed class SiliconFlowChatRequestPolicy : PipelinePolicy
{
    internal const string CandidateCoverageBudgetMetadataKey = "chatapp_internal_candidate_budget";
    internal const string CandidateCoverageBudgetMetadataValue = "2048";
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        using var buffer = new MemoryStream();
        message.Request.Content!.WriteTo(buffer, message.CancellationToken);
        Apply(message, buffer);
        ProcessNext(message, pipeline, currentIndex);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        using var buffer = new MemoryStream();
        await message.Request.Content!.WriteToAsync(buffer, message.CancellationToken);
        Apply(message, buffer);
        await ProcessNextAsync(message, pipeline, currentIndex);
    }

    private static void Apply(PipelineMessage message, MemoryStream buffer)
    {
        buffer.Position = 0;
        var body = JsonNode.Parse(buffer)!.AsObject();
        // Factory-generated reasoning requests always carry reasoning_effort;
        // utility and explicit Off requests omit it. Preserve every other field.
        body["enable_thinking"] = body["reasoning_effort"] is not null;
        // OpenAI 2.7 emits max_completion_tokens; this provider documents
        // max_tokens as its output (excluding reasoning) token limit.
        if (body.TryGetPropertyValue("max_completion_tokens", out var maxTokens))
        {
            body.Remove("max_completion_tokens");
            body["max_tokens"] = maxTokens;
        }
        if (body["metadata"] is JsonObject metadata && metadata.TryGetPropertyValue(CandidateCoverageBudgetMetadataKey, out var marker))
        {
            if (marker is not JsonValue value || !value.TryGetValue<string>(out var budget) || budget != CandidateCoverageBudgetMetadataValue ||
                body["reasoning_effort"] is not JsonValue effort || !effort.TryGetValue<string>(out var reasoning) || reasoning != "high")
                throw new InvalidOperationException("Invalid internal candidate budget marker.");
            metadata.Remove(CandidateCoverageBudgetMetadataKey);
            if (metadata.Count == 0) body.Remove("metadata");
            body["thinking_budget"] = 2048;
        }
        else if (body["metadata"] is not JsonObject && body["metadata"]?.ToJsonString().Contains($"\"{CandidateCoverageBudgetMetadataKey}\":", StringComparison.Ordinal) == true)
            throw new InvalidOperationException("Invalid internal candidate budget metadata shape.");
        message.Request.Content = BinaryContent.Create(BinaryData.FromString(body.ToJsonString()));
    }
}
