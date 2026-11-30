namespace Application.Common.Interfaces;

public record FileScanResult(bool IsClean, string? ThreatName = null);

/// <summary>
/// Pluggable malware/virus scanning hook invoked before persisting uploaded files.
/// Default implementation is a no-op; replace with ClamAV / Defender / cloud AV in production.
/// </summary>
public interface IFileScanner
{
    Task<FileScanResult> ScanAsync(Stream content, string fileName, CancellationToken cancellationToken = default);
}

