using System.Text.Json.Serialization;
using Asp.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Starter.ServiceDefaults;

/// <summary>
/// What every process that serves HTTP needs: token checks, error responses, rate limits, health
/// endpoints and telemetry. The API and the separate services all start from this, so they behave the same.
/// </summary>
public static class ServiceDefaultsSetup
{
    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder, string serviceName)
    {
        if (!builder.Environment.IsDevelopment())
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
        }

        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services
            .AddTokenAuthentication(builder.Configuration)
            .AddApiRateLimiting(builder.Configuration)
            .AddTelemetry(builder.Configuration, serviceName);

        builder.Services
            .AddControllers()
            .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        builder.Services
            .AddApiVersioning(options =>
            {
                options.DefaultApiVersion = new ApiVersion(1, 0);
                options.ReportApiVersions = true;
                options.ApiVersionReader = new UrlSegmentApiVersionReader();
            })
            .AddMvc()
            .AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'V";
                options.SubstituteApiVersionInUrl = true;
            })
            .AddOpenApi();

        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
        builder.Services.AddHealthChecks();
        builder.AddCorsAndForwardedHeaders();

        return builder;
    }

    /// <summary>Adds the shared middleware in the order it has to run, and maps controllers and health endpoints.</summary>
    public static WebApplication UseServiceDefaults(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi().WithDocumentPerVersion().AllowAnonymous();
        }
        else
        {
            app.UseHsts();
        }

        app.Use(async (context, next) =>
        {
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            await next();
        });

        app.UseCors();
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseAuthorization();

        app.MapControllers();
        app.MapHealthEndpoints();
        return app;
    }

    private static void AddCorsAndForwardedHeaders(this WebApplicationBuilder builder)
    {
        var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
        {
            // The SPA is normally served from the same origin (dev proxy or nginx), so no origins is the default.
            // Credentials are allowed only for explicitly listed origins because the refresh token is a cookie.
            if (allowedOrigins.Length > 0)
            {
                policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
            }
        }));

        if (builder.Configuration.GetValue<bool>("ReverseProxy:TrustForwardedHeaders"))
        {
            // Only enable when the service is reachable exclusively through a trusted proxy (nginx, Azure front door),
            // otherwise clients could spoof their IP and dodge per-IP rate limits.
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                // One entry per proxy in front of the service. Too low and every client shares the outer proxy's IP;
                // too high and clients can spoof theirs.
                options.ForwardLimit = builder.Configuration.GetValue("ReverseProxy:ForwardLimit", 1);
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            });
        }
    }
}
