using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Starter.ServiceDefaults;

namespace Starter.Assistant;

[Route("api/v{version:apiVersion}/assistant")]
public sealed class AssistantController(IAssistantService assistant) : ApiControllerBase
{
    /// <summary>Lets the client hide the assistant when it is not configured.</summary>
    [HttpGet]
    public AssistantStatusDto Status() => new(assistant.Enabled);

    /// <summary>Existing items in the project that mean much the same as a title being typed.</summary>
    [HttpPost("similar-work-items")]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public Task<IReadOnlyList<SimilarWorkItemDto>> Similar(SimilarWorkItemsRequest request, CancellationToken cancellationToken) =>
        assistant.FindSimilarAsync(request, cancellationToken);

    /// <summary>
    /// Answers from the project's work items and comments. A project the assistant knows nothing about,
    /// including one that does not exist, gives an empty answer.
    /// </summary>
    [HttpPost("projects/{projectId:guid}/questions")]
    [EnableRateLimiting(RateLimitPolicies.Assistant)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public Task<ProjectAnswerDto> Ask(Guid projectId, AskProjectRequest request, CancellationToken cancellationToken) =>
        assistant.AskAsync(projectId, request, cancellationToken);
}
