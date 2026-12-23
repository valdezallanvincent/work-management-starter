using Starter.Api;
using Starter.Api.ErrorHandling;
using Starter.Api.Security;
using Starter.Application;
using Starter.Infrastructure;
using Starter.Infrastructure.Persistence;
using Starter.Infrastructure.Persistence.Seeding;
using Starter.Messaging;
using Starter.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("starter-api");

builder.Services
    // Before the core, so that their tables exist when a core migration moves older data into them.
    .AddModules(builder.Configuration)
    .AddApplication()
    .AddInfrastructure(builder.Configuration)
    .AddMigrations<StarterDbContext>()
    .AddMessaging(builder.Configuration)
    .AddApiSecurity()
    .AddSingleton<IExceptionMapper, CoreExceptionMapper>();

var app = builder.Build();

if (args.Contains("--migrate"))
{
    // Lets a deployment update the schema with the application image before new instances start.
    await app.MigrateDatabasesAsync();
    return;
}

app.UseServiceDefaults();
app.MapPublicKeys();

await app.MigrateDatabasesOnStartupAsync();
await app.Services.SeedDevelopmentDataAsync();
await app.RunAsync();

public partial class Program;
