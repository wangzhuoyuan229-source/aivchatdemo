using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;

internal sealed class ProviderTrace(string directory, string secret, int maxRequests) : DelegatingHandler(
    new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
{
    private int sends;

    public static RemoteChatModel Create(ChatConnection connection, string output, int maxHttpRequests = 600) =>
        Construct(connection, new HttpClient(new ProviderTrace(output, connection.ApiKey, maxHttpRequests))
        {
            Timeout = TimeSpan.FromMinutes(5)
        });

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern RemoteChatModel Construct(ChatConnection connection, HttpClient client);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri;
        if (uri is null || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "api.deepseek.com" || uri.Port != 443 ||
            uri.AbsolutePath != "/v1/chat/completions" || request.Method != HttpMethod.Post)
            throw new InvalidOperationException("The baseline is restricted to the official DeepSeek chat endpoint.");

        ct.ThrowIfCancellationRequested();
        var sequence = ++sends;
        if (sequence > maxRequests)
            throw new OperationCanceledException("The baseline HTTP request limit was reached.");

        var now = DateTimeOffset.UtcNow;
        var outgoing = await request.Content!.ReadAsStringAsync(ct);
        Write("http-requests.jsonl", new { sequence, timeUtc = now, body = RemoveSecret(outgoing) });
        var timer = Stopwatch.StartNew();
        try
        {
            var response = await base.SendAsync(request, ct);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                Write("http-responses.jsonl", new { sequence, status, elapsedMs = timer.ElapsedMilliseconds });
                return response;
            }

            var payload = await response.Content.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            var usage = root.TryGetProperty("usage", out var usageValue) ? usageValue.Clone() : (JsonElement?)null;
            var model = root.TryGetProperty("model", out var modelValue) ? modelValue.GetString() : null;
            var choice = root.GetProperty("choices")[0];
            var message = choice.GetProperty("message");
            var content = message.TryGetProperty("content", out var text) ? text.GetString() : null;
            var finishReason = choice.TryGetProperty("finish_reason", out var finish) ? finish.GetString() : null;
            Write("http-responses.jsonl", new
            {
                sequence, status, elapsedMs = timer.ElapsedMilliseconds, usage, model, finishReason,
                content = content is null ? null : RemoveSecret(content)
            });
            return response;
        }
        catch (Exception error)
        {
            Write("http-responses.jsonl", new { sequence, error = error.GetType().Name, elapsedMs = timer.ElapsedMilliseconds });
            throw;
        }
    }

    private string RemoveSecret(string value) => value.Replace(secret, "[REDACTED]", StringComparison.Ordinal);

    private void Write<T>(string name, T row) =>
        File.AppendAllText(Path.Combine(directory, name), RemoveSecret(JsonSerializer.Serialize(row)) + "\n");
}
