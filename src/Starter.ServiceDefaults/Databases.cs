using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Starter.ServiceDefaults;

/// <summary>
/// Each module owns its tables, in a schema of its own, with its own migrations. In the single API all
/// modules use one database; as a separate service, a module has a database to itself. The module's
/// code is the same either way: only the connection string differs.
/// </summary>
public static class Databases
{
    public const string MigrationsTable = "__EFMigrationsHistory";

    public static IServiceCollection AddModuleDatabase<TContext>(this IServiceCollection services, IConfiguration configuration, string schema)
        where TContext : DbContext
    {
        var connectionString = configuration.GetConnectionString("Database");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Connection string 'Database' is not configured.");
        }

        services.AddDbContext<TContext>(options => options.UseSqlServer(connectionString, sql => sql
            .EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null)
            .MigrationsHistoryTable(MigrationsTable, schema)));
        services.AddHealthChecks().AddDbContextCheck<TContext>($"{schema}-database", tags: ["ready"]);
        return services.AddMigrations<TContext>();
    }

    /// <summary>Includes a context when databases are migrated. They run in the order they were added.</summary>
    public static IServiceCollection AddMigrations<TContext>(this IServiceCollection services)
        where TContext : DbContext =>
        services.AddSingleton(new MigratedContext(typeof(TContext)));

    /// <summary>Convenient for local development. Production runs the image with --migrate as a deployment step.</summary>
    public static Task MigrateDatabasesOnStartupAsync(this WebApplication app) =>
        app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup") ? app.MigrateDatabasesAsync() : Task.CompletedTask;

    public static async Task MigrateDatabasesAsync(this WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        foreach (var context in scope.ServiceProvider.GetServices<MigratedContext>())
        {
            app.Logger.LogInformation("Applying migrations for {Context}", context.Type.Name);
            await ((DbContext)scope.ServiceProvider.GetRequiredService(context.Type)).Database.MigrateAsync();
        }
    }

    private sealed record MigratedContext(Type Type);
}
