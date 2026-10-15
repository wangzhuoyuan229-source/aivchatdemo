using System.Text;
using System.Text.RegularExpressions;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Removes model reasoning before either display or control-marker parsing.</summary>
internal sealed partial class ReasoningOutputFilter
{
    private static readonly string[] TagNames = ["think", "analysis", "reasoning"];
    private readonly StringBuilder _pending = new();
    private readonly Stack<string> _tags = new();
    private bool _awaitingBody = true;

    public static string Clean(string raw)
    {
        var filter = new ReasoningOutputFilter();
        return filter.Push(raw) + filter.Complete();
    }

    public string Push(string delta)
    {
        _pending.Append(delta);
        return Drain(completing: false);
    }

    public string Complete() => Drain(completing: true);

    private string Drain(bool completing)
    {
        var output = new StringBuilder();
        if (_awaitingBody)
        {
            var text = _pending.ToString();
            var firstTag = ReasoningTagRegex().Match(text);
            if (!firstTag.Success && !completing)
                return string.Empty;

            // Some providers omit the opening <think>. Hold an ambiguous leading
            // preamble until its closing tag is known so it never flashes in the UI.
            // Parentheses and quotes can also start reasoning, so untagged prose
            // is preserved at completion rather than guessed to be the final body.
            if (firstTag.Success && firstTag.Groups[1].Length > 0)
                _pending.Remove(0, firstTag.Index);
            _awaitingBody = false;
        }

        while (_pending.Length > 0)
        {
            var text = _pending.ToString();
            var tag = ReasoningTagRegex().Match(text);
            if (tag.Success)
            {
                if (_tags.Count == 0) output.Append(text.AsSpan(0, tag.Index));
                if (tag.Groups[1].Length > 0)
                {
                    if (_tags.TryPeek(out var opening) &&
                        string.Equals(opening, tag.Groups[2].Value, StringComparison.OrdinalIgnoreCase))
                        _tags.Pop();
                }
                else if (tag.Groups[3].Length == 0)
                {
                    _tags.Push(tag.Groups[2].Value);
                }
                _pending.Remove(0, tag.Index + tag.Length);
                continue;
            }

            var partial = PotentialTagSuffixLength(text);
            var emit = text.Length - partial;
            if (_tags.Count == 0) output.Append(text.AsSpan(0, emit));
            _pending.Remove(0, emit);
            if (completing)
            {
                // A lone less-than sign can be prose; a named partial tag is hidden.
                if (_tags.Count == 0 && _pending.ToString() == "<") output.Append('<');
                _pending.Clear();
            }
            break;
        }

        return output.ToString();
    }

    private static int PotentialTagSuffixLength(string text)
    {
        var index = text.LastIndexOf('<');
        if (index < 0) return 0;
        var tail = text.AsSpan(index + 1);
        if (tail.StartsWith("/")) tail = tail[1..];
        foreach (var name in TagNames)
        {
            if (name.AsSpan().StartsWith(tail, StringComparison.OrdinalIgnoreCase))
                return text.Length - index;
            if (tail.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                tail.Length > name.Length && !tail.Contains('>') &&
                (char.IsWhiteSpace(tail[name.Length]) || tail[name.Length..].SequenceEqual("/")))
                return text.Length - index;
        }
        return 0;
    }

    [GeneratedRegex(@"<(/?)(think|analysis|reasoning)(?:\s+[^>]*?)?(/?)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReasoningTagRegex();
}
