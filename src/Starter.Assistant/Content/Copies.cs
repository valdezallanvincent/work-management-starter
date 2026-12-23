using Microsoft.Data.SqlTypes;

namespace Starter.Assistant.Content;

/// <summary>
/// The assistant answers from its own copy of the content, because it may run as a separate service
/// that cannot read the API's tables. Messages keep the copy current, usually within seconds.
/// </summary>
public abstract class Copy
{
    /// <summary>The id of the original.</summary>
    public required Guid Id { get; init; }

    /// <summary>The version of the original that this copy reflects.</summary>
    public long Version { get; private set; }

    /// <summary>The latest full sync that included the original.</summary>
    public int SyncNumber { get; private set; }

    /// <summary>
    /// Messages can arrive late or in the wrong order. Returns false when this one is older than the
    /// copy, which then has to stay as it is.
    /// </summary>
    public bool TryAdvance(long version, int syncNumber)
    {
        SyncNumber = Math.Max(SyncNumber, syncNumber);
        if (version < Version)
        {
            return false;
        }

        Version = version;
        return true;
    }
}

public sealed class WorkItemCopy : Copy
{
    public Guid ProjectId { get; set; }

    public string Title { get; private set; } = string.Empty;

    /// <summary>The version in which the title last changed. See <see cref="Document.EmbeddedTitleVersion"/>.</summary>
    public long TitleVersion { get; private set; }

    public string Status { get; set; } = string.Empty;

    public string Priority { get; set; } = string.Empty;

    public Guid? AssigneeId { get; set; }

    public DateOnly? DueDate { get; set; }

    public void SetTitle(string title)
    {
        if (Title != title)
        {
            Title = title;
            TitleVersion = Version;
        }
    }
}

public sealed class PersonCopy : Copy
{
    public string DisplayName { get; set; } = string.Empty;
}

/// <summary>
/// One searchable text, with its vector: the description of a work item, or one comment. A document of
/// a work item has the same id as the work item.
/// </summary>
/// <remarks>
/// The vector is made from the title of the work item followed by this text, because a comment alone
/// ("agreed, do it Monday") means little. So a changed title makes the vectors of all its comments out of
/// date too. The vector remembers which title and text it was made from, and is out of date as soon as
/// either has a newer version. That holds in whatever order the changes arrive.
/// </remarks>
public sealed class Document : Copy
{
    /// <summary>Part of the column type, so changing it needs a migration and a rebuilt index.</summary>
    public const int Dimensions = 768;

    public required Guid WorkItemId { get; init; }

    public required bool IsComment { get; init; }

    public string? Text { get; private set; }

    /// <summary>The version in which the text last changed.</summary>
    public long TextVersion { get; private set; }

    /// <summary>
    /// Deleted comments leave this mark behind for a while. Without it, an older message that arrives
    /// late would bring the comment back.
    /// </summary>
    public bool IsDeleted { get; private set; }

    /// <summary>Null until it is indexed, and when the model rejected the text.</summary>
    public SqlVector<float>? Embedding { get; private set; }

    /// <summary>The model and prefix that made the vector. Vectors of different models cannot be compared.</summary>
    public string? EmbeddedWith { get; private set; }

    public long? EmbeddedTitleVersion { get; private set; }

    public long? EmbeddedTextVersion { get; private set; }

    public void SetText(string? text)
    {
        if (!IsDeleted && Text != text)
        {
            Text = text;
            TextVersion = Version;
        }
    }

    public void Delete()
    {
        IsDeleted = true;
        Text = null;
        Embedding = null;
    }
}

/// <summary>A full sync that has finished. Copies with a lower number are of things that no longer exist.</summary>
public sealed class CompletedSync
{
    public required int Number { get; init; }

    public required DateTimeOffset CompletedAtUtc { get; init; }
}
