using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Starter.ServiceDefaults;

namespace Starter.Assistant.Content;

public sealed class AssistantDbContext(DbContextOptions<AssistantDbContext> options) : DbContext(options)
{
    public const string Schema = "assistant";

    public DbSet<WorkItemCopy> WorkItems => Set<WorkItemCopy>();

    public DbSet<PersonCopy> People => Set<PersonCopy>();

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<CompletedSync> CompletedSyncs => Set<CompletedSync>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // Text columns are wider than what the API accepts today, so raising a limit there does not
        // break this module.
        modelBuilder.Entity<WorkItemCopy>(builder =>
        {
            ConfigureCopy(builder, "WorkItems");
            builder.Property(w => w.Title).HasMaxLength(500);
            builder.Property(w => w.Status).HasMaxLength(50);
            builder.Property(w => w.Priority).HasMaxLength(50);
            builder.HasIndex(w => w.ProjectId);
        });

        modelBuilder.Entity<PersonCopy>(builder =>
        {
            ConfigureCopy(builder, "People");
            builder.Property(p => p.DisplayName).HasMaxLength(200);
        });

        // There is no foreign key to WorkItems: a comment can arrive before its work item.
        modelBuilder.Entity<Document>(builder =>
        {
            ConfigureCopy(builder, "Documents");
            builder.Property(d => d.EmbeddedWith).HasMaxLength(300);
            builder.Property(d => d.Embedding).HasColumnType($"vector({Document.Dimensions})");
            builder.HasIndex(d => d.WorkItemId);
        });

        modelBuilder.Entity<CompletedSync>(builder =>
        {
            builder.ToTable("CompletedSyncs");
            builder.HasKey(s => s.Number);
            builder.Property(s => s.Number).ValueGeneratedNever();
        });
    }

    private static void ConfigureCopy<T>(EntityTypeBuilder<T> builder, string table)
        where T : Copy
    {
        builder.ToTable(table);
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();

        // Two messages about the same thing can be handled at the same moment. The one that saves last
        // then fails and is retried, instead of overwriting newer content.
        builder.Property(c => c.Version).IsConcurrencyToken();
        builder.Property(c => c.SyncNumber).IsConcurrencyToken();
    }
}

/// <summary>
/// Used only by the dotnet-ef tool. Adding migrations does not open a connection, so a local
/// placeholder is enough; `database update` reads the real string from the --connection argument.
/// </summary>
internal sealed class AssistantDesignTimeFactory : IDesignTimeDbContextFactory<AssistantDbContext>
{
    public AssistantDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AssistantDbContext>()
            .UseSqlServer("Server=localhost;Database=Starter;TrustServerCertificate=True", sql => sql.MigrationsHistoryTable(Databases.MigrationsTable, AssistantDbContext.Schema))
            .Options);
}
