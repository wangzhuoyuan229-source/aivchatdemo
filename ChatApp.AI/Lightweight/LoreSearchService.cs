using System.Text.RegularExpressions;
using ChatApp.Core.Lightweight;

namespace ChatApp.AI.Lightweight;

public sealed partial class LoreSearchService : ILoreSearch, IDisposable
{
    private readonly MoegirlSearch moegirl;
    private readonly MediaWikiSearch encyclopedia;

    public LoreSearchService() : this(MediaWikiSearch.CreateHandler(), MediaWikiSearch.CreateHandler()) { }

    internal LoreSearchService(HttpMessageHandler moegirlHandler, HttpMessageHandler encyclopediaHandler)
    {
        moegirl = new(moegirlHandler);
        encyclopedia = new(encyclopediaHandler, "https://zh.wikipedia.org", "/w/api.php", "/wiki/");
    }

    public async Task<IReadOnlyList<LoreArticle>> SearchAsync(LoreQuery query, CancellationToken ct)
    {
        var batches = await Task.WhenAll(SearchSourceAsync(moegirl, query, ct),
            SearchSourceAsync(encyclopedia, query, ct));
        ct.ThrowIfCancellationRequested();
        var work = query.Work.Trim();
        var candidates = batches.SelectMany(batch => batch.Articles)
            .Where(article => work.Length == 0 || article.Title.Contains(work, StringComparison.OrdinalIgnoreCase)
                || article.Extract.Contains(work, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(article => (article.Title.Trim(), article.Extract.Trim()))
            .ToArray();
        if (candidates.Length == 0 && batches.All(batch => batch.Error is not null))
            throw new InvalidOperationException(string.Join(" ", batches.Select(batch => batch.Error).Distinct()));

        var name = query.Role.Trim();
        var exact = candidates.Where(article => article.Title.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        var possibleAlternates = candidates.Where(article => article.Title.StartsWith(name + "（", StringComparison.Ordinal)
            || article.Title.StartsWith(name + " (", StringComparison.Ordinal)
            || article.Title.StartsWith(name + "(", StringComparison.Ordinal)).ToArray();
        var stage = ExplicitStage().Match(query.SceneHint);
        if (stage.Success)
        {
            var heading = stage.Groups[1].Value.Trim();
            var matches = possibleAlternates.Where(article => heading.Length > 0
                && article.Title[name.Length..].Trim(' ', '（', '）', '(', ')').Equals(heading, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            return matches;
        }
        return [.. exact, .. possibleAlternates];
    }

    private static async Task<(IReadOnlyList<LoreArticle> Articles, string? Error)> SearchSourceAsync(
        ILoreSearch source, LoreQuery query, CancellationToken ct)
    {
        try
        {
            return (await source.SearchAsync(query, ct), null);
        }
        catch (InvalidOperationException error)
        {
            return ([], error.Message);
        }
    }

    [GeneratedRegex(@"(?:时间线|剧情阶段)\s*[：:=为]\s*([^，。；！？、\r\n]{1,40})")]
    private static partial Regex ExplicitStage();

    public void Dispose()
    {
        moegirl.Dispose();
        encyclopedia.Dispose();
    }
}
