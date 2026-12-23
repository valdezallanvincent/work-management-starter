using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Starter.ServiceDefaults;

/// <summary>The HTTP meaning of an exception. <paramref name="Code"/> is stable, so clients can rely on it.</summary>
public sealed record ApiProblem(int Status, string Title, string Code);

/// <summary>Each module registers one of these for the exceptions it throws on purpose.</summary>
public interface IExceptionMapper
{
    ApiProblem? Map(Exception exception);
}

/// <summary>
/// Translates known exceptions into RFC 9457 problem responses. Anything unrecognised becomes a
/// generic 500 whose details stay in the logs, correlated by the trace id in the response.
/// </summary>
internal sealed class ApiExceptionHandler(
    IProblemDetailsService problemDetailsService,
    IEnumerable<IExceptionMapper> mappers,
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    private static readonly ApiProblem Unexpected = new(StatusCodes.Status500InternalServerError, "An unexpected error occurred", "internal_error");

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation("Request was cancelled by the client");
            return true;
        }

        var problem = exception is BadHttpRequestException refused
            // The web server's own complaint, for example 413 when the request is too large.
            ? new ApiProblem(refused.StatusCode, "The request cannot be read", "bad_request")
            : mappers.Select(m => m.Map(exception)).FirstOrDefault(p => p is not null) ?? Unexpected;
        if (problem.Status == StatusCodes.Status500InternalServerError)
        {
            logger.LogError(exception, "Unhandled exception for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        }
        else if (problem.Status == StatusCodes.Status503ServiceUnavailable)
        {
            logger.LogWarning(exception, "External service unavailable for {Path}", httpContext.Request.Path);
        }

        httpContext.Response.StatusCode = problem.Status;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = problem.Status,
                Title = problem.Title,
                // Messages of mapped exceptions are written for end users; internal errors never leak details.
                Detail = problem == Unexpected ? null : exception.Message,
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = problem.Code },
            },
            Exception = exception,
        });
    }
}
