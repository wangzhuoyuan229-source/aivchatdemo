using System.Reflection;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Settings;

namespace ChatApp.Tests;

public class ChatHttpProxyPolicyTests
{
    [Fact]
    public void SharedRuntimeUsesDirectHandlerForExactApprovedChatEndpoint()
    {
        var provider = new ChatKernelProvider();
        try
        {
            provider.GetRuntime(new AiSettings { ApiBaseUrl = "https://api.siliconflow.cn/v1", ApiKey = "test-placeholder" });
            var client = Assert.IsType<HttpClient>(typeof(ChatKernelProvider)
                .GetField("_httpClient", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(provider));
            Assert.False(Handler(client).UseProxy);
        }
        finally
        {
            provider.Invalidate();
        }
    }

    [Theory]
    [InlineData("https://api.siliconflow.cn/v1", false)]
    [InlineData("HTTPS://API.SILICONFLOW.CN:443/v1", false)]
    [InlineData("https://api.siliconflow.cn:8443/v1", true)]
    [InlineData("https://api.siliconflow.cn.example/v1", true)]
    [InlineData("https://other.api.siliconflow.cn/v1", true)]
    [InlineData("https://api.openai.com/v1", true)]
    public void ChatFactoryUsesOnlyExactApprovedAuthority(string endpoint, bool useProxy)
    {
        using var client = KernelFactory.CreateChatHttpClient(endpoint, TimeSpan.FromSeconds(17));
        Assert.Equal(useProxy, Handler(client).UseProxy);
        Assert.Null(Handler(client).ServerCertificateCustomValidationCallback);
        Assert.Equal(KernelFactory.NormalizeEndpoint(endpoint), client.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(17), client.Timeout);
    }

    [Fact]
    public void GenericEmbeddingTransportKeepsSystemProxyAndDefaultTimeout()
    {
        using var generic = KernelFactory.CreateHttpClient("https://api.siliconflow.cn/v1");
        using var chat = KernelFactory.CreateChatHttpClient("https://api.siliconflow.cn/v1");
        Assert.True(Handler(generic).UseProxy);
        Assert.Null(Handler(generic).ServerCertificateCustomValidationCallback);
        Assert.Equal(TimeSpan.FromMinutes(5), generic.Timeout);
        Assert.Equal(generic.Timeout, chat.Timeout);
        Assert.Equal(generic.BaseAddress, chat.BaseAddress);
    }

    [Theory]
    [InlineData("http://api.siliconflow.cn/v1")]
    [InlineData("https://127.0.0.1/v1")]
    [InlineData("https://localhost/v1")]
    public void ChatFactoryRetainsRemoteEndpointValidation(string endpoint)
    {
        Assert.Throws<InvalidOperationException>(() => KernelFactory.CreateChatHttpClient(endpoint));
    }

    [Fact]
    public void CallerOwnedClientRetainsHandlerAndTimeout()
    {
        using var handler = new HttpClientHandler { UseProxy = true };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.siliconflow.cn/v1"), Timeout = TimeSpan.FromSeconds(23) };
        KernelFactory.Build(new AiSettings { ApiKey = "test-placeholder" }, chatHttpClient: client);
        Assert.Same(handler, Handler(client));
        Assert.True(handler.UseProxy);
        Assert.Null(handler.ServerCertificateCustomValidationCallback);
        Assert.Equal(TimeSpan.FromSeconds(23), client.Timeout);
    }

    [Fact]
    public void SharedRuntimeReusesClientAndRebuildsRouteWhenEndpointChanges()
    {
        var provider = new ChatKernelProvider();
        try
        {
            var settings = new AiSettings { ApiBaseUrl = "https://api.siliconflow.cn/v1", ApiKey = "test-placeholder" };
            var first = provider.GetRuntime(settings);
            var firstClient = CachedClient(provider);
            var second = provider.GetRuntime(settings);
            Assert.Same(first.Kernel, second.Kernel);
            Assert.Same(firstClient, CachedClient(provider));
            provider.GetRuntime(new AiSettings { ApiBaseUrl = "https://api.openai.com/v1", ApiKey = "test-placeholder" });
            Assert.NotSame(firstClient, CachedClient(provider));
            Assert.True(Handler(CachedClient(provider)).UseProxy);
        }
        finally
        {
            provider.Invalidate();
        }
    }

    private static HttpClient CachedClient(ChatKernelProvider provider) => Assert.IsType<HttpClient>(
        typeof(ChatKernelProvider).GetField("_httpClient", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(provider));

    private static HttpClientHandler Handler(HttpClient client) => Assert.IsType<HttpClientHandler>(
        typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(client));
}
