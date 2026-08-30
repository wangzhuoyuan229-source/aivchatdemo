using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace ChatApp.AI.Diagnostics;

/// <summary>
/// Lightweight per-turn latency tracing for chat orchestration. It records wall-clock
/// durations only; message content is never stored or logged. Logging is best-effort
/// and must never change chat behavior.
/// </summary>
internal sealed class ChatTurnTelemetry
{
    public string Scope { get; init; } = "chat";

    public long SceneDirectorMs { get; set; }

    public long SpeakerDirectorMs { get; set; }

    public long MemoryPrepareMs { get; set; }

    public long KnowledgeRetrieveMs { get; set; }

    public long ContextBuildMs { get; set; }

    public long HttpFirstTokenMs { get; set; }

    public long StreamTotalMs { get; set; }

    public long TurnTotalMs { get; set; }

    public int PromptChars { get; set; }

    public int ResponseChars { get; set; }

    public int SpeakerCount { get; set; }

    public static long ElapsedMs(long startedTimestamp) =>
        (long)Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds;

    public static long StartTimestamp() => Stopwatch.GetTimestamp();

    public static async Task<T> MeasureAsync<T>(
        Func<Task<T>> action,
        Action<long> recordDuration)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return await action();
        }
        finally
        {
            recordDuration(ElapsedMs(started));
        }
    }

    public void Log(ILogger logger)
    {
        try
        {
            logger.LogInformation(
                "Chat turn telemetry [{Scope}]: sceneDirector={SceneDirectorMs}ms, " +
                "speakerDirector={SpeakerDirectorMs}ms, memoryPrepare={MemoryPrepareMs}ms, " +
                "knowledgeRetrieve={KnowledgeRetrieveMs}ms, contextBuild={ContextBuildMs}ms, " +
                "firstToken={HttpFirstTokenMs}ms, stream={StreamTotalMs}ms, turn={TurnTotalMs}ms, " +
                "speakers={SpeakerCount}, promptChars={PromptChars}, responseChars={ResponseChars}",
                Scope,
                SceneDirectorMs,
                SpeakerDirectorMs,
                MemoryPrepareMs,
                KnowledgeRetrieveMs,
                ContextBuildMs,
                HttpFirstTokenMs,
                StreamTotalMs,
                TurnTotalMs,
                SpeakerCount,
                PromptChars,
                ResponseChars);
        }
        catch
        {
            // Telemetry must never fail a chat turn.
        }
    }
}
