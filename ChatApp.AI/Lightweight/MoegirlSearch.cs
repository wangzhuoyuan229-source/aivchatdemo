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
    private const string Origin = "https://" + Host;
    private readonly HttpClient client;

    public MoegirlSearch() : this(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false
    }) { }

    public MoegirlSearch(HttpMessageHandler handler)
    {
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
            return [];
        }
        catch (Exception error) when (error is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<LoreArticle>> LookupAsync(string term, CancellationToken ct)
    {
        var url = Origin + "/api.php?action=query&format=json&formatversion=2&generator=search"
            + "&gsrnamespace=0&gsrlimit=3&prop=extracts&exintro=1&explaintext=1&exchars=600&exlimit=3"
            + "&gsrsearch=" + Uri.EscapeDataString(term);
        var json = await client.GetStringAsync(url, ct);
        using var result = JsonDocument.Parse(json);
        var articles = new List<LoreArticle>();
        if (result.RootElement.ValueKind != JsonValueKind.Object
            || !result.RootElement.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.Object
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
            articles.Add(new(title, Origin + "/zh-cn/" + Uri.EscapeDataString(title.Replace(' ', '_')), extract[..Math.Min(600, extract.Length)]));
        }
        return articles;
    }

    public void Dispose() => client.Dispose();
}
