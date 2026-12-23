namespace Starter.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public bool SeedDevelopmentData { get; set; }
}

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    /// <summary>Password for every seeded account. Required when seeding; never committed.</summary>
    public string? DefaultPassword { get; set; }
}
