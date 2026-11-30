using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Storage;

/// <summary>
/// Resolves and verifies the private file storage base path in a single place.
/// </summary>
public static class StoragePaths
{
    public static string ResolveBasePath(IConfiguration configuration)
    {
        var configured = configuration["FileStorage:BasePath"];
        var rawPath = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "App_Data", "storage")
            : configured;

        return Path.GetFullPath(rawPath);
    }

    public static void EnsureWritable(string basePath, ILogger logger)
    {
        try
        {
            Directory.CreateDirectory(basePath);
            var probeFile = Path.Combine(basePath, $".write-probe-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probeFile, "ok");
            File.Delete(probeFile);
            logger.LogInformation("Private file storage path verified writable: {BasePath}", basePath);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"FileStorage:BasePath '{basePath}' is not writable at startup. Check folder permissions or FileStorage:BasePath configuration.",
                ex);
        }
    }
}

