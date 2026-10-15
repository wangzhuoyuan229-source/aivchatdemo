using System.Text;
using System.Text.RegularExpressions;
using ChatApp.Core.Models;

namespace ChatApp.AI.SemanticKernel;

/// <summary>
/// Parses the private control token used by the chat model to select retrieved
/// knowledge images. The token is never exposed in the visible message stream.
/// </summary>
internal static partial class KnowledgeImageSelection
{
    private static readonly string[] MarkerPrefixes =
        ["[[knowledge-image", "[[suggested-reply", "[[suggested_reply", "[[建议回复", "[[time-advance", "[[scene-change"];

    internal sealed record Result(
        string Text,
        IReadOnlyList<int> DocumentIds,
        IReadOnlyList<string> SuggestedReplies,
        bool TimeAdvanceRequested,
        bool SceneChangeRequested);

    public static Result Parse(string raw, IReadOnlyCollection<KnowledgeImageHit> candidates, int maxImages = 3)
    {
        raw = ReasoningOutputFilter.Clean(raw ?? string.Empty);
        var allowed = candidates.Select(c => c.DocumentId).ToHashSet();
        var selected = new List<int>();
        foreach (Match match in ImageMarkerRegex().Matches(raw))
        {
            if (!int.TryParse(match.Groups[1].Value, out var id) ||
                !allowed.Contains(id) || selected.Contains(id) || selected.Count >= maxImages)
                continue;
            selected.Add(id);
        }

        var suggestions = SuggestionMarkerRegex().Matches(raw)
            .Select(match => match.Groups[1].Value.Trim())
            .Where(option => option.Length is > 0 and <= 24)
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToList();

        var timeAdvanceRequested = TimeAdvanceMarkerRegex().IsMatch(raw);
        var sceneChangeRequested = SceneChangeMarkerRegex().IsMatch(raw);
        var filter = new ControlMarkerFilter();
        var clean = (filter.Push(raw) + filter.Complete()).Trim();
        return new Result(clean, selected, suggestions, timeAdvanceRequested, sceneChangeRequested);
    }

    internal sealed class StreamFilter
    {
        private readonly ReasoningOutputFilter _reasoning = new();
        private readonly ControlMarkerFilter _markers = new();

        public string Push(string delta) => _markers.Push(_reasoning.Push(delta));

        public string Complete() => _markers.Push(_reasoning.Complete()) + _markers.Complete();
    }

    private sealed class ControlMarkerFilter
    {
        private readonly StringBuilder _pending = new();
        private bool _insideMarker;

        public string Push(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return string.Empty;
            _pending.Append(delta);
            var output = new StringBuilder();

            while (_pending.Length > 0)
            {
                if (_insideMarker)
                {
                    var end = IndexOf(_pending, "]]", StringComparison.Ordinal);
                    if (end < 0) break;
                    _pending.Remove(0, end + 2);
                    _insideMarker = false;
                    continue;
                }

                var (marker, prefixLength) = FindEarliestMarker(_pending);
                if (marker >= 0)
                {
                    output.Append(_pending.ToString(0, marker));
                    _pending.Remove(0, marker + prefixLength);
                    _insideMarker = true;
                    continue;
                }

                var keep = LongestMarkerPrefixSuffix(_pending);
                var emit = _pending.Length - keep;
                if (emit > 0)
                {
                    output.Append(_pending.ToString(0, emit));
                    _pending.Remove(0, emit);
                }
                break;
            }

            return output.ToString();
        }

        public string Complete()
        {
            if (_insideMarker)
            {
                _pending.Clear();
                _insideMarker = false;
                return string.Empty;
            }

            var tail = _pending.ToString();
            _pending.Clear();
            // A lone bracket can be prose; a named partial control token is private.
            return tail.Length > 2 && MarkerPrefixes.Any(prefix =>
                prefix.StartsWith(tail, StringComparison.OrdinalIgnoreCase))
                ? string.Empty
                : tail;
        }

        private static int LongestMarkerPrefixSuffix(StringBuilder value)
        {
            var longest = 0;
            foreach (var prefix in MarkerPrefixes)
            {
                var max = Math.Min(value.Length, prefix.Length - 1);
                for (var length = max; length > longest; length--)
                {
                    var suffix = value.ToString(value.Length - length, length);
                    if (prefix.StartsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        longest = length;
                        break;
                    }
                }
            }
            return longest;
        }

        private static (int Index, int PrefixLength) FindEarliestMarker(StringBuilder value)
        {
            var earliest = -1;
            var prefixLength = 0;
            foreach (var prefix in MarkerPrefixes)
            {
                var index = IndexOf(value, prefix, StringComparison.OrdinalIgnoreCase);
                if (index < 0 || (earliest >= 0 && index >= earliest)) continue;
                earliest = index;
                prefixLength = prefix.Length;
            }
            return (earliest, prefixLength);
        }

        private static int IndexOf(StringBuilder value, string needle, StringComparison comparison)
        {
            if (value.Length < needle.Length) return -1;
            return value.ToString().IndexOf(needle, comparison);
        }
    }

    [GeneratedRegex(@"\[\[knowledge-image\s*:\s*(\d+)\s*\]\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImageMarkerRegex();

    [GeneratedRegex(@"\[\[(?:suggested-reply|suggested_reply|建议回复)\s*[:：]\s*([^\]\r\n]*)\]\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SuggestionMarkerRegex();

    [GeneratedRegex(@"\[\[time-advance(?:\s*:\s*[^\]\r\n]*)?\s*\]\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimeAdvanceMarkerRegex();

    [GeneratedRegex(@"\[\[scene-change(?:\s*:\s*[^\]\r\n]*)?\s*\]\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SceneChangeMarkerRegex();
}
