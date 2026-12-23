using Microsoft.AspNetCore.Http;
using Starter.ServiceDefaults;

namespace Starter.Assistant;

public sealed class AssistantDisabledException()
    : Exception("The assistant is not enabled in this installation.");

/// <summary>The model could not be reached, did not answer in time, or failed.</summary>
public sealed class AssistantUnavailableException(Exception innerException)
    : Exception("The assistant is not available right now. Try again later.", innerException);

internal sealed class AssistantExceptionMapper : IExceptionMapper
{
    public ApiProblem? Map(Exception exception) => exception switch
    {
        AssistantDisabledException => new(StatusCodes.Status404NotFound, "Feature not enabled", "feature_disabled"),
        AssistantUnavailableException => new(StatusCodes.Status503ServiceUnavailable, "Service unavailable", "ai_unavailable"),
        _ => null,
    };
}
