namespace Domain.Common;

/// <summary>
/// Marker for integration events crossing module boundaries
/// (e.g. OrderPaid from Payments → Learning).
/// </summary>
public interface IIntegrationEvent
{
    Guid EventId { get; }
    DateTimeOffset OccurredOnUtc { get; }
}
