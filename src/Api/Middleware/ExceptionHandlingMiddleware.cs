using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Application.Common.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Middleware;

/// <summary>
/// Global exception handling middleware that maps application, validation, database,
/// and infrastructure exceptions to RFC 7807 ProblemDetails responses with structured Serilog logging.
/// </summary>
public class ExceptionHandlingMiddleware(
    RequestDelegate next,
    ILogger<ExceptionHandlingMiddleware> logger,
    IHostEnvironment environment)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
        var userId = context.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous";
        var clientIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var method = context.Request.Method;
        var path = context.Request.Path.Value ?? "/";

        var (problemDetails, isClientCancellation) = MapException(context, exception);

        if (isClientCancellation)
        {
            logger.LogInformation(
                "Request cancelled by client: {Method} {Path} | UserId={UserId} | TraceId={TraceId}",
                method, path, userId, traceId);
        }
        else if (problemDetails.Status >= 500)
        {
            logger.LogError(
                exception,
                "Unhandled exception ({ExceptionType}) on {Method} {Path} -> {StatusCode} | UserId={UserId} | ClientIp={ClientIp} | TraceId={TraceId} | Message={Message}",
                exception.GetType().Name, method, path, problemDetails.Status, userId, clientIp, traceId, exception.Message);
        }
        else
        {
            logger.LogWarning(
                exception,
                "Handled exception ({ExceptionType}) on {Method} {Path} -> {StatusCode} | UserId={UserId} | ClientIp={ClientIp} | TraceId={TraceId} | Message={Message}",
                exception.GetType().Name, method, path, problemDetails.Status, userId, clientIp, traceId, exception.Message);
        }

        if (context.Response.HasStarted)
        {
            logger.LogWarning(
                "Cannot write ProblemDetails response because response has already started. TraceId={TraceId}",
                traceId);
            return;
        }

        problemDetails.Instance ??= path;
        problemDetails.Extensions["traceId"] = traceId;

        if (environment.IsDevelopment() && problemDetails.Status >= 500)
        {
            problemDetails.Extensions["exceptionType"] = exception.GetType().FullName;
            problemDetails.Extensions["detailMessage"] = exception.Message;
            if (exception.InnerException != null)
            {
                problemDetails.Extensions["innerException"] = exception.InnerException.Message;
            }
        }

        context.Response.Clear();
        context.Response.StatusCode = problemDetails.Status ?? StatusCodes.Status500InternalServerError;
        context.Response.Headers["X-Trace-Id"] = traceId;

        await context.Response.WriteAsJsonAsync(
            problemDetails,
            JsonOptions,
            contentType: "application/problem+json; charset=utf-8");
    }

    private static (ProblemDetails Problem, bool IsClientCancellation) MapException(HttpContext context, Exception exception)
    {
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
        {
            return (new ProblemDetails
            {
                Status = 499,
                Title = "Client Closed Request",
                Detail = "The request was cancelled by the client."
            }, true);
        }

        var problem = exception switch
        {
            ValidationException validationEx => new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Validation Error",
                Detail = "One or more validation errors occurred.",
                Extensions =
                {
                    ["errors"] = validationEx.Errors
                        .GroupBy(e => e.PropertyName)
                        .ToDictionary(
                            g => g.Key,
                            g => g.Select(e => e.ErrorMessage).ToArray())
                }
            },

            ArgumentNullException or ArgumentException or FormatException or JsonException => new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Bad Request",
                Detail = exception.Message
            },

            BadHttpRequestException badHttpEx => new ProblemDetails
            {
                Status = badHttpEx.StatusCode,
                Title = badHttpEx.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? "Payload Too Large"
                    : "Bad Request",
                Detail = badHttpEx.Message
            },

            UnauthorizedAccessException unauthorizedEx => new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "Forbidden",
                Detail = unauthorizedEx.Message
            },

            KeyNotFoundException notFoundEx => new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Not Found",
                Detail = notFoundEx.Message
            },

            DbUpdateConcurrencyException => new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Concurrency Conflict",
                Detail = "The record was modified by another request. Please refresh and try again."
            },

            DbUpdateException => new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Database Conflict",
                Detail = "A database constraint prevented saving the changes. Please check for duplicate or invalid references."
            },

            ConflictException conflictEx => new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Conflict",
                Detail = conflictEx.Message
            },

            InvalidOperationException => new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "Internal Server Error",
                Detail = "An unexpected error occurred. Please try again later."
            },

            TimeoutException or TaskCanceledException => new ProblemDetails
            {
                Status = StatusCodes.Status504GatewayTimeout,
                Title = "Gateway Timeout",
                Detail = "The operation timed out. Please try again."
            },

            HttpRequestException => new ProblemDetails
            {
                Status = StatusCodes.Status502BadGateway,
                Title = "External Service Error",
                Detail = "A downstream service failed to respond properly. Please try again later."
            },

            NotImplementedException => new ProblemDetails
            {
                Status = StatusCodes.Status501NotImplemented,
                Title = "Not Implemented",
                Detail = "This feature is not yet implemented."
            },

            _ => new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "Internal Server Error",
                Detail = "An unexpected error occurred. Please try again later."
            }
        };

        return (problem, false);
    }
}
