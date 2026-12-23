using Starter.Messaging;
using Starter.ServiceDefaults;

namespace Starter.Assistant.Service;

/// <summary>Runs the assistant module as a process of its own, with a database of its own.</summary>
public sealed class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.AddServiceDefaults("starter-assistant");
        builder.Services
            .AddAssistantModule(builder.Configuration)
            .AddMessaging(builder.Configuration);

        var app = builder.Build();
        if (args.Contains("--migrate"))
        {
            // Lets a deployment update the schema with the application image before new instances start.
            await app.MigrateDatabasesAsync();
            return;
        }

        app.UseServiceDefaults();
        await app.MigrateDatabasesOnStartupAsync();
        await app.RunAsync();
    }
}
