using System.Text.Json;
using ChatApp.Core.Lightweight;

namespace ChatApp.AI.Lightweight;

public interface ILoreSearch
{
    Task<IReadOnlyList<LoreArticle>> SearchAsync(LoreQuery query, CancellationToken ct);
}

public sealed class MoegirlSearch : ILoreSearch, IDisposable
{
    public const string Host = "zh.moegirl.org.cn";
    private readonly MediaWikiSearch search;

    public MoegirlSearch() : this(MediaWikiSearch.CreateHandler()) { }

    public MoegirlSearch(HttpMessageHandler handler) =>
        search = new(handler, "https://" + Host, "/api.php", "/zh-cn/");

    public Task<IReadOnlyList<LoreArticle>> SearchAsync(LoreQuery query, CancellationToken ct) =>
        search.SearchAsync(query, ct);

    public void Dispose() => search.Dispose();
}

internal sealed class MediaWikiSearch : ILoreSearch, IDisposable
{
    private readonly HttpClient client;
    private readonly string origin;
    private readonly string apiPath;
    private readonly string articlePath;

    internal static HttpMessageHandler CreateHandler() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false
    };

    public MediaWikiSearch(HttpMessageHandler handler, string origin, string apiPath, string articlePath)
    {
        this.origin = origin;
        this.apiPath = apiPath;
        this.articlePath = articlePath;
        client = new HttpClient(handler) { MaxResponseContentBufferSize = 262144 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ChatAppLite/2.0");
    }

    public async Task<IReadOnlyList<LoreArticle>> SearchAsync(LoreQuery query, CancellationToken ct)
    {
        var role = query.Role.Trim();
        var work = query.Work.Trim();
        if (role.Length is < 1 or > 80 || work.Length > 80)
            throw new InvalidOperationException("请填写公开角色名，作品名可选，每项最多 80 个字符。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var articles = await LookupAsync(work.Length == 0 ? role : $"{role} {work}", deadline.Token);
            return articles.Count == 0 && work.Length > 0 ? await LookupAsync(role, deadline.Token) : articles;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("资料查询超时。");
        }
        catch (HttpRequestException error) when (error.StatusCode is
            System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests)
        {
            throw new InvalidOperationException("资料站访问受限。");
        }
        catch (HttpRequestException error)
        {
            throw new InvalidOperationException(error.StatusCode is null ? "无法连接资料站。" : "资料站未能完成查询。");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("无法解析资料站返回的内容。");
        }
    }

    private async Task<IReadOnlyList<LoreArticle>> LookupAsync(string term, CancellationToken ct)
    {
        var url = origin + apiPath + "?action=query&format=json&formatversion=2&generator=search"
            + "&gsrnamespace=0&gsrlimit=3&prop=extracts&exintro=1&explaintext=1&exchars=600&exlimit=3"
            + "&gsrsearch=" + Uri.EscapeDataString(term);
        var json = await client.GetStringAsync(url, ct);
        using var result = JsonDocument.Parse(json);
        var articles = new List<LoreArticle>();
        if (result.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException();
        if (result.RootElement.TryGetProperty("error", out var error))
        {
            var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            throw new InvalidOperationException(code is "readapidenied" or "permissiondenied" or "ratelimited"
                ? "资料站访问受限。" : "资料站未能完成查询。");
        }
        if (!result.RootElement.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.Object
            || !query.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
            return articles;
        foreach (var page in pages.EnumerateArray().Take(3))
        {
            if (page.ValueKind != JsonValueKind.Object
                || !page.TryGetProperty("title", out var titleValue) || titleValue.ValueKind != JsonValueKind.String
                || !page.TryGetProperty("extract", out var value) || value.ValueKind != JsonValueKind.String)
                continue;
            var title = titleValue.GetString();
            var extract = value.GetString()?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(title))
                continue;
            if (extract.Length == 0)
                continue;
            articles.Add(new(title, origin + articlePath + Uri.EscapeDataString(title.Replace(' ', '_')), extract[..Math.Min(600, extract.Length)]));
        }
        return articles;
    }

    public void Dispose() => client.Dispose();
}
