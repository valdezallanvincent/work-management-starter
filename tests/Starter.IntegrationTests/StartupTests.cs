using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Starter.Infrastructure.Persistence;
using Starter.Messaging;
using Starter.Notifications;

namespace Starter.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class StartupTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Modules:Notifications", "false", "Messaging:Transport")]
    [InlineData("Jwt:PrivateKey", "not-a-key", "Jwt:PrivateKey")]
    [InlineData("Jwt:PrivateKey", "", "PrivateKey")]
    public void Settings_that_cannot_work_stop_the_api_with_a_clear_message(string setting, string value, string expected)
    {
        using var api = factory.WithWebHostBuilder(builder => builder.UseSetting(setting, value));

        var exception = Assert.ThrowsAny<Exception>(() => api.CreateClient());

        Assert.Contains(expected, exception.ToString(), StringComparison.Ordinal);
    }

    /// <summary>With three copies and no database yet, one has to create it while the others wait.</summary>
    [Fact]
    public async Task Copies_can_start_together_without_a_database()
    {
        var copies = Enumerable.Range(0, 3).Select(_ => factory.WithWebHostBuilder(builder => builder
            .UseEnvironment("Development")
            .UseSetting("ConnectionStrings:Database", factory.ConnectionString("FirstStartTests"))
            .UseSetting("Database:SeedDevelopmentData", "true")
            .UseSetting("Seed:DefaultPassword", ApiFactory.Password))).ToList();

        await Task.WhenAll(copies.Select(copy => Task.Run(() => copy.CreateClient().Dispose(), Ct)));

        var users = await copies[0].Services.WithDbAsync((StarterDbContext db) => db.Users.CountAsync(Ct));
        Assert.Equal(5, users);
        foreach (var copy in copies)
        {
            await copy.DisposeAsync();
        }
    }

    /// <summary>Notifications used to be part of the core. Upgrading must not lose or repeat any.</summary>
    [Fact]
    public async Task Upgrading_moves_existing_notifications_into_their_module()
    {
        var connectionString = factory.ConnectionString("UpgradeTests");
        var (user, item, handled, pending) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var old = new StarterDbContext(new DbContextOptionsBuilder<StarterDbContext>().UseSqlServer(connectionString).Options))
        {
            await old.GetService<IMigrator>().MigrateAsync("InitialCreate", Ct);
            await old.Database.ExecuteSqlAsync($"""
                INSERT INTO Users (Id, Email, DisplayName, Role, PasswordHash, IsActive, FailedLoginCount, CreatedAtUtc)
                VALUES ({user}, 'dana@example.test', 'Dana Reyes', 'Member', 'x', 1, 0, SYSUTCDATETIME());
                INSERT INTO Notifications (Id, RecipientId, Message, WorkItemId, CreatedAtUtc, ReadAtUtc)
                VALUES (NEWID(), {user}, 'Before the upgrade', {item}, SYSUTCDATETIME(), SYSUTCDATETIME());
                INSERT INTO ProcessedMessages (MessageId, Consumer, ProcessedAtUtc)
                VALUES ({handled}, 'handler', SYSUTCDATETIME());
                INSERT INTO OutboxMessages (Id, Type, Payload, OccurredAtUtc, NextAttemptAtUtc, AttemptCount)
                VALUES ({pending}, 'work-item-assigned.v1', {PayloadBeforeTheUpgrade(user, item)}, SYSUTCDATETIME(), SYSUTCDATETIME(), 0);
                """, Ct);
        }

        await using var upgraded = factory.WithWebHostBuilder(builder => builder.UseSetting("ConnectionStrings:Database", connectionString));
        await upgraded.Services.DrainOutboxAsync(Ct);

        var notifications = await upgraded.Services.WithDbAsync((NotificationsDbContext db) => db.Notifications.OrderBy(n => n.CreatedAtUtc).ToListAsync(Ct));
        Assert.Equal(["Before the upgrade", "You were assigned \"Sent before, handled after\"."], notifications.Select(n => n.Message));
        Assert.NotNull(notifications[0].ReadAtUtc);
        var processed = await upgraded.Services.WithDbAsync((NotificationsDbContext db) => db.ProcessedMessages.Select(m => m.MessageId).ToListAsync(Ct));
        Assert.Equal(new[] { handled, pending }.Order(), processed.Order());
    }

    private static string PayloadBeforeTheUpgrade(Guid assigneeId, Guid workItemId) => MessageJson.Serialize(new
    {
        workItemId,
        projectId = Guid.NewGuid(),
        title = "Sent before, handled after",
        assigneeId,
        assignedById = (Guid?)null,
        occurredAtUtc = DateTimeOffset.UtcNow,
    });
}
