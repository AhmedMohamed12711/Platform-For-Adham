using System.Text.Json;
using Application.Common.Interfaces;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Caching;

/// <summary>
/// Resilient distributed cache service wrapping <see cref="IDistributedCache"/>.
/// Degrades gracefully to database fallback if the cache backend is temporarily unavailable.
///
/// Cache key versioning: all keys are prefixed with "v1:" to allow cache invalidation on deployments.
/// NOTE: This implementation assumes a single-server deployment (IDistributedCache backed by IMemoryCache).
/// For multi-server deployments, replace IDistributedCache with a Redis-backed implementation.
/// </summary>
public class DistributedCacheService(
    IDistributedCache distributedCache,
    ILogger<DistributedCacheService> logger) : ICacheService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(5);
    private const string CacheVersion = "v1";

    // Sentinel value stored in cache to represent a known null/empty result.
    // Prevents "cache stampede" on repeated lookups for things that don't exist.
    private const string NullSentinel = "__null__";

    private static string VersionedKey(string key) =>
        key.StartsWith(CacheVersion + ":", StringComparison.Ordinal) ? key : $"{CacheVersion}:{key}";

    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            var bytes = await distributedCache.GetAsync(VersionedKey(key), cancellationToken);
            if (bytes == null || bytes.Length == 0)
                return default;

            var json = System.Text.Encoding.UTF8.GetString(bytes);
            if (json == NullSentinel)
                return default;

            return JsonSerializer.Deserialize<T>(bytes, SerializerOptions);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cache read failed for key {CacheKey}. Falling back to data source.", key);
            return default;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var options = new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = ttl ?? DefaultTtl
            };

            byte[] bytes;
            if (value is null)
            {
                bytes = System.Text.Encoding.UTF8.GetBytes(NullSentinel);
            }
            else
            {
                bytes = JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);
            }

            await distributedCache.SetAsync(VersionedKey(key), bytes, options, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cache write failed for key {CacheKey}. Continuing without caching.", key);
        }
    }

    public async Task<T> GetOrSetAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var vKey = VersionedKey(key);
            var bytes = await distributedCache.GetAsync(vKey, cancellationToken);
            if (bytes != null && bytes.Length > 0)
            {
                var json = System.Text.Encoding.UTF8.GetString(bytes);
                if (json == NullSentinel)
                    return default!;

                var cached = JsonSerializer.Deserialize<T>(bytes, SerializerOptions);
                if (cached is not null)
                    return cached;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cache read failed for key {CacheKey}. Calling factory.", key);
        }

        var value = await factory(cancellationToken);

        // Cache even null results (as sentinel) to prevent cache stampede on missing data
        try
        {
            var options = new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = ttl ?? DefaultTtl
            };

            byte[] bytes;
            if (value is null)
            {
                bytes = System.Text.Encoding.UTF8.GetBytes(NullSentinel);
            }
            else
            {
                bytes = JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);
            }

            await distributedCache.SetAsync(VersionedKey(key), bytes, options, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cache write failed for key {CacheKey}. Continuing without caching.", key);
        }

        return value!;
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await distributedCache.RemoveAsync(VersionedKey(key), cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cache invalidation failed for key {CacheKey}.", key);
        }
    }
}
