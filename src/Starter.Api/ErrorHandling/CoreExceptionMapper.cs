using Starter.Application.Common.Exceptions;
using Starter.Domain.Common;
using Starter.ServiceDefaults;

namespace Starter.Api.ErrorHandling;

internal sealed class CoreExceptionMapper : IExceptionMapper
{
    public ApiProblem? Map(Exception exception) => exception switch
    {
        DomainException e => new(StatusCodes.Status422UnprocessableEntity, "Business rule violated", e.Code),
        NotFoundException => new(StatusCodes.Status404NotFound, "Resource not found", "not_found"),
        ForbiddenAccessException => new(StatusCodes.Status403Forbidden, "Forbidden", "forbidden"),
        ConflictException e => new(StatusCodes.Status409Conflict, "Conflict", e.Code),
        ConcurrencyConflictException => new(StatusCodes.Status409Conflict, "Concurrency conflict", "concurrency_conflict"),
        AuthenticationFailedException => new(StatusCodes.Status401Unauthorized, "Authentication failed", "authentication_failed"),
        _ => null,
    };
}
