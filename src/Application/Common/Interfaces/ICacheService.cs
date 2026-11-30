namespace Application.Common.Interfaces;

/// <summary>
/// Distributed cache abstraction (backed by Redis when configured, or In-Memory Distributed Cache fallback).
/// </summary>
public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default);

    Task SetAsync<T>(string key, T value, TimeSpan? ttl = null, CancellationToken cancellationToken = default);

    Task<T> GetOrSetAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default);

    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

public static class CacheKeys
{
    public const string CategoriesAll = "catalog:categories:all";
    public const string SoftwareTagsAll = "catalog:software-tags:all";
    public static string CourseBySlug(string slug) => $"catalog:course:slug:{slug.ToLowerInvariant()}";
}

