using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure.Data;

namespace ChatApp.Infrastructure.Repositories;

/// <summary>
/// JSON-file cache for avatar face regions. It stores only normalized coordinates
/// and never stores image bytes, API keys or chat content.
/// </summary>
public sealed class JsonFaceRegionCache : IFaceRegionCache
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private const int MaxEntries = 200;
    private static readonly TimeSpan FoundTtl = TimeSpan.FromDays(30);
    private static readonly TimeSpan NotFoundTtl = TimeSpan.FromDays(1);

    public JsonFaceRegionCache()
        : this(Path.Combine(AppPaths.AppDataDir, "avatar-face-cache.json"))
    {
    }

    internal JsonFaceRegionCache(string path)
    {
        _path = path;
        Load();
    }

    public async Task<FaceRegionCacheResult> TryGetAsync(FaceRegionCacheKey key, CancellationToken ct = default)
    {
        var hash = HashKey(key);
        await _gate.WaitAsync(ct);
        try
        {
            if (!_entries.TryGetValue(hash, out var entry))
                return new FaceRegionCacheResult(false, null);
            var ttl = entry.Found ? FoundTtl : NotFoundTtl;
            if (DateTime.UtcNow - entry.CreatedAt > ttl)
            {
                _entries.Remove(hash);
                Save();
                return new FaceRegionCacheResult(false, null);
            }

            entry.LastAccessedAt = DateTime.UtcNow;
            return new FaceRegionCacheResult(true, entry.ToRegion());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetAsync(FaceRegionCacheKey key, ImageFaceRegion? region, CancellationToken ct = default)
    {
        var hash = HashKey(key);
        await _gate.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            _entries[hash] = region is null
                ? new Entry { Found = false, CreatedAt = now, LastAccessedAt = now }
                : new Entry
                {
                    Found = true,
                    Left = region.Left,
                    Top = region.Top,
                    Right = region.Right,
                    Bottom = region.Bottom,
                    CreatedAt = now,
                    LastAccessedAt = now
                };

            if (_entries.Count > MaxEntries)
            {
                foreach (var old in _entries
                             .OrderBy(pair => pair.Value.LastAccessedAt)
                             .Take(_entries.Count - MaxEntries)
                             .Select(pair => pair.Key)
                             .ToList())
                    _entries.Remove(old);
            }

            Save();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var json = File.ReadAllText(_path);
            var file = JsonSerializer.Deserialize<CacheFile>(json, JsonOptions);
            if (file?.Entries is null) return;
            foreach (var pair in file.Entries)
            {
                if (pair.Value is not null)
                    _entries[pair.Key] = pair.Value;
            }
        }
        catch
        {
            _entries.Clear();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var file = new CacheFile
            {
                Version = 1,
                Entries = _entries
            };
            File.WriteAllText(_path, JsonSerializer.Serialize(file, JsonOptions));
        }
        catch
        {
            // Cache writes are best-effort; avatar matching falls back to remote vision.
        }
    }

    private static string HashKey(FaceRegionCacheKey key)
    {
        var normalized = string.Join(
            '\n',
            Path.GetFullPath(key.SourcePath),
            key.FileSize.ToString(),
            key.LastWriteTimeUtc.Ticks.ToString(),
            key.VisionApiBaseUrl.Trim(),
            key.VisionModel.Trim(),
            key.SubjectHint.Trim());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private sealed class CacheFile
    {
        public int Version { get; set; }
        public Dictionary<string, Entry> Entries { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class Entry
    {
        public bool Found { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public double Right { get; set; }
        public double Bottom { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime LastAccessedAt { get; set; }

        public ImageFaceRegion? ToRegion() => Found
            ? new ImageFaceRegion
            {
                Left = Left,
                Top = Top,
                Right = Right,
                Bottom = Bottom
            }
            : null;
    }
}
