using ChatApp.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.AI.SemanticKernel;

/// <summary>
/// Process-wide cache of chat kernels and their underlying <see cref="HttpClient"/>,
/// keyed by the effective endpoint, chat model and API key. Reusing one HttpClient
/// per configuration keeps TCP/TLS connections alive across role-play replies,
/// scene routing and memory summaries. The old client is disposed only when the
/// effective configuration changes.
/// </summary>
public sealed class ChatKernelProvider
{
    public static ChatKernelProvider Shared { get; } = new();

    private readonly object _gate = new();
    private string _signature = string.Empty;
    private Kernel? _kernel;
    private IChatCompletionService? _chatService;
    private HttpClient? _httpClient;

    public (Kernel Kernel, IChatCompletionService ChatService) GetRuntime(AiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var signature = BuildSignature(settings);
        lock (_gate)
        {
            if (_signature == signature && _kernel is not null && _chatService is not null)
                return (_kernel, _chatService);

            DisposeCurrentRuntime();
            _httpClient = KernelFactory.CreateChatHttpClient(settings.ApiBaseUrl);
            _kernel = KernelFactory.Build(settings, chatHttpClient: _httpClient);
            _chatService = _kernel.GetRequiredService<IChatCompletionService>();
            _signature = signature;
            return (_kernel, _chatService);
        }
    }

    /// <summary>Disposes the cached runtime immediately. The next call rebuilds it.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            DisposeCurrentRuntime();
            _signature = string.Empty;
        }
    }

    internal static string BuildSignature(AiSettings settings)
    {
        var endpoint = KernelFactory.NormalizeEndpoint(settings.ApiBaseUrl).ToString().TrimEnd('/');
        return string.Join(
            '\n',
            endpoint,
            (settings.ChatModel ?? string.Empty).Trim(),
            settings.ApiKey ?? string.Empty);
    }

    private void DisposeCurrentRuntime()
    {
        _httpClient?.Dispose();
        _httpClient = null;
        _kernel = null;
        _chatService = null;
    }
}
