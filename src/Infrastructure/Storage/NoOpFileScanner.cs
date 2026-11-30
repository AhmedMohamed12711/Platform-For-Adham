using Application.Common.Interfaces;

namespace Infrastructure.Storage;

/// <summary>
/// Default no-op file scanner. Allows uploads when no AV engine is configured.
/// </summary>
public class NoOpFileScanner : IFileScanner
{
    public Task<FileScanResult> ScanAsync(Stream content, string fileName, CancellationToken cancellationToken = default)
        => Task.FromResult(new FileScanResult(true));
}

