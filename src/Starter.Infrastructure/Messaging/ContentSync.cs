namespace Starter.Infrastructure.Messaging;

/// <summary>One full sync of all content. The database hands out the numbers, so a later sync has a higher one.</summary>
public sealed class ContentSync
{
    public int Number { get; private set; }

    public required DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>When everything had been sent. Null while the sync runs, and when it failed.</summary>
    public DateTimeOffset? FinishedAtUtc { get; set; }
}

/// <summary>The part of the "Ai" settings that concerns the core. The rest belongs to the assistant module.</summary>
public sealed class ContentSyncOptions
{
    public const string SectionName = "Ai";

    /// <summary>Whether to tell the assistant about content at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Sends everything once after each start. Can be turned off when there is so much content that
    /// this takes too long; then turn it on for one start after AI was off, or for a new, empty assistant.
    /// </summary>
    public bool SyncOnStartup { get; set; } = true;
}
