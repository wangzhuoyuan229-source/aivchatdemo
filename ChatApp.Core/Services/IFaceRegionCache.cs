using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public sealed record FaceRegionCacheKey(
    string SourcePath,
    long FileSize,
    DateTime LastWriteTimeUtc,
    string VisionApiBaseUrl,
    string VisionModel,
    string SubjectHint);

public sealed record FaceRegionCacheResult(bool IsHit, ImageFaceRegion? Region);

/// <summary>Persistent cache for avatar face-location results (coordinates only).</summary>
public interface IFaceRegionCache
{
    Task<FaceRegionCacheResult> TryGetAsync(FaceRegionCacheKey key, CancellationToken ct = default);

    Task SetAsync(FaceRegionCacheKey key, ImageFaceRegion? region, CancellationToken ct = default);
}
