using System.ComponentModel.DataAnnotations;

namespace Starter.Assistant;

public sealed record AssistantStatusDto(bool Enabled);

public sealed record SimilarWorkItemsRequest(
    Guid ProjectId,
    [Required, StringLength(200, MinimumLength = 3)] string Title);

public sealed record SimilarWorkItemDto(Guid Id, string Title, string Status, string? AssigneeName);

public sealed record AskProjectRequest(
    [Required, StringLength(500, MinimumLength = 3)] string Question);

/// <summary>
/// <see cref="Answer"/> is null when nothing relevant was found or the model's answer cited none of
/// the sources it was given.
/// </summary>
public sealed record ProjectAnswerDto(string? Answer, IReadOnlyList<AnswerSourceDto> Sources);

public sealed record AnswerSourceDto(int Number, Guid WorkItemId, string Title, bool IsComment, string Excerpt);
