using Microsoft.SemanticKernel;

namespace ChatApp.AI.SemanticKernel;

internal enum ReplyQualityRecoveryMode { None, Once }
internal sealed record ReplyAuditItemResult(string ItemId, string Kind, ReplyQualityStatus Status,
    ReplyQualityFailureKind FailureKind, string? Reason, bool CanRecover, int Attempt, ReplyAuditTiming Timing,
    string? InputSha256 = null);
internal sealed record ReplyQualityRecoveryEvent(string ItemId, string Kind, string Event, int Attempt);
internal sealed record ReplyQualityAuditObservation(string AuditInvocationId, int RoleId, string CandidateSha256, ReplyQualityResult Result);
internal interface IReplyQualityAuditObserver
{
    void OnCompleted(ReplyQualityAuditObservation observation);
}

internal sealed class ReplyRecoveryBudget(ReplyQualityRecoveryMode mode, CancellationToken caller) : IDisposable
{
    private CancellationTokenSource? recovery;
    public bool Attempted => recovery is not null;
    public bool TryBegin(CancellationToken scope, out CancellationToken token)
    {
        token = default;
        if (mode != ReplyQualityRecoveryMode.Once || recovery is not null || caller.IsCancellationRequested || scope.IsCancellationRequested) return false;
        recovery = CancellationTokenSource.CreateLinkedTokenSource(caller, scope);
        recovery.CancelAfter(TimeSpan.FromSeconds(30));
        token = recovery.Token;
        return true;
    }
    public void Dispose() => recovery?.Dispose();
}

internal readonly record struct ReplyRequestFailure(ReplyQualityFailureKind Kind, bool CanRecover, bool PaymentStopped)
{
    public static ReplyRequestFailure Classify(Exception error)
    {
        if (error is OperationCanceledException or TimeoutException) return new(ReplyQualityFailureKind.Timeout, true, false);
        int? status = error switch
        {
            HttpRequestException http => (int?)http.StatusCode,
            HttpOperationException http => (int?)http.StatusCode,
            System.ClientModel.ClientResultException client => client.Status,
            _ => null
        };
        if (error is not (HttpRequestException or HttpOperationException or System.ClientModel.ClientResultException))
            return new(ReplyQualityFailureKind.Unknown, false, false);
        return new(ReplyQualityFailureKind.Transport, status is null or 0 or 408 or 429 || status >= 500 && status <= 599, status == 402);
    }
}

internal static class ReplyAuditFingerprint
{
    // Logical request fingerprint; transport wire bytes have a separate fingerprint.
    public static string Compute(Microsoft.SemanticKernel.ChatCompletion.ChatHistory history, PromptExecutionSettings settings)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            System.Text.Json.JsonSerializer.Serialize(new
            {
                Messages = history.Select(message => new { Role = message.Role.ToString(), message.Content }),
                Settings = System.Text.Json.JsonSerializer.SerializeToElement(settings, settings.GetType())
            })))).ToLowerInvariant();
}
