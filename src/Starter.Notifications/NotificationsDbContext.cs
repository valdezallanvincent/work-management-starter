using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Starter.Messaging;
using Starter.ServiceDefaults;

namespace Starter.Notifications;

public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public const string Schema = "notifications";

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new ProcessedMessageConfiguration());
        modelBuilder.Entity<Notification>(builder =>
        {
            builder.ToTable("Notifications");
            builder.HasKey(n => n.Id);
            builder.Property(n => n.Id).ValueGeneratedNever();
            builder.Property(n => n.Message).HasMaxLength(Notification.MessageMaxLength).IsRequired();
            builder.HasIndex(n => new { n.RecipientId, n.CreatedAtUtc });
        });
    }
}

/// <summary>
/// Used only by the dotnet-ef tool. Adding migrations does not open a connection, so a local
/// placeholder is enough; `database update` reads the real string from the --connection argument.
/// </summary>
internal sealed class NotificationsDesignTimeFactory : IDesignTimeDbContextFactory<NotificationsDbContext>
{
    public NotificationsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<NotificationsDbContext>()
            .UseSqlServer("Server=localhost;Database=Starter;TrustServerCertificate=True", sql => sql.MigrationsHistoryTable(Databases.MigrationsTable, NotificationsDbContext.Schema))
            .Options);
}
