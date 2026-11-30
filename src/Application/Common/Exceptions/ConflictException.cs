namespace Application.Common.Exceptions;

/// <summary>
/// Represents a domain/business rule conflict (mapped to HTTP 409 Conflict).
/// Use this instead of InvalidOperationException for expected 409 conflict responses.
/// </summary>
public class ConflictException(string message) : Exception(message);

