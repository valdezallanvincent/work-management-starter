using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Starter.Infrastructure.Messaging;

namespace Starter.Api.Configuration;

/// <summary>
/// Optional traces and metrics over OTLP. Off by default so the starter runs without a collector.
/// The endpoint, headers and sampling use the standard OTEL_* environment variables.
/// </summary>
internal static class TelemetrySetup
{
    public static IServiceCollection AddTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("OpenTelemetry:Enabled"))
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(configuration["OpenTelemetry:ServiceName"] ?? "starter-api"))
            .WithTracing(tracing => tracing
                .AddSource(MessagingDiagnostics.SourceName)
                .AddAspNetCoreInstrumentation(options =>
                    options.Filter = context => !context.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation()
                // EF Core runs on SqlClient, so its queries are covered without the EF-specific
                // instrumentation, which is still a preview package.
                .AddSqlClientInstrumentation()
                .AddProcessor<OrphanSqlSpanFilter>())
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .UseOtlpExporter();

        services.AddSingleton<OrphanSqlSpanFilter>();
        return services;
    }

    /// <summary>
    /// Drops SQL spans that belong to no request or message. The outbox poll runs every few seconds
    /// and would otherwise bury the useful traces under single-query ones.
    /// </summary>
    internal sealed class OrphanSqlSpanFilter : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            if (data.Parent is null && data.ParentSpanId == default && data.Source.Name.Contains("SqlClient", StringComparison.Ordinal))
            {
                data.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            }
        }
    }
}
