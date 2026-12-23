using System.Text.Json;
using System.Text.Json.Serialization;
using Asp.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.WebUtilities;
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
    /// <summary>Requests are small pieces of JSON. The web server's own limit of 30 MB would only help an attacker.</summary>
    private const int MaxRequestBytes = 1024 * 1024;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder, string serviceName)
    {
        if (!builder.Environment.IsDevelopment())
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
        }

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = MaxRequestBytes;
        });

        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services
            .AddTokenAuthentication(builder.Configuration)
            .AddApiRateLimiting(builder.Configuration)
            .AddTelemetry(builder.Configuration, serviceName);

        builder.Services
            .AddControllers(UseOnlyJson)
            .AddJsonOptions(options => UseReadableJson(options.JsonSerializerOptions));
        // ASP.NET Core has a second set of these settings. The API description follows that one, so both have to be the same.
        builder.Services.ConfigureHttpJsonOptions(options => UseReadableJson(options.SerializerOptions));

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
            .AddApiDescription();

        builder.Services.AddRequestTimeouts(options => options.DefaultPolicy = new RequestTimeoutPolicy { Timeout = RequestTimeout });
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = CompleteError);
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
        builder.Services.AddHealthChecks();
        builder.AddCorsAndForwardedHeaders();

        return builder;
    }

    /// <summary>Adds the shared middleware in the order it has to run, and maps controllers and health endpoints.</summary>
    public static WebApplication UseServiceDefaults(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseOneFormat();
        app.UseResponseHeaders();
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        if (app.Environment.IsDevelopment())
        {
            app.UseApiDescription();
        }
        else
        {
            app.UseHsts();
        }

        app.UseCors();
        app.UseTimeLimit();
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseAuthorization();

        app.MapControllers();
        app.MapHealthEndpoints();
        return app;
    }

    /// <summary>Enums are words. Numbers are numbers, and not also accepted as text.</summary>
    private static void UseReadableJson(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter());
        options.NumberHandling = JsonNumberHandling.Strict;
    }

    /// <summary>
    /// JSON is all that goes in and out. This is set here and not with [Produces] on the controllers, because that
    /// would also label errors as plain JSON, and their standard asks for application/problem+json.
    /// </summary>
    private static void UseOnlyJson(MvcOptions options)
    {
        options.OutputFormatters.RemoveType<StringOutputFormatter>();
        options.OutputFormatters.OfType<SystemTextJsonOutputFormatter>().Single().SupportedMediaTypes.Remove("text/json");
        var input = options.InputFormatters.OfType<SystemTextJsonInputFormatter>().Single().SupportedMediaTypes;
        input.Clear();
        input.Add("application/json");
    }

    /// <summary>Some errors come from ASP.NET Core itself. This gives them what the API's own errors have.</summary>
    private static void CompleteError(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        if (problem is ValidationProblemDetails validation)
        {
            // About "title", the way it was sent, and not about "Title", its name in the code.
            validation.Errors = validation.Errors.ToDictionary(error => JsonNamingPolicy.CamelCase.ConvertName(error.Key), error => error.Value);
        }

        // The name of the status, for example "not_found", unless there is a more exact code already.
        var name = ReasonPhrases.GetReasonPhrase(problem.Status ?? context.HttpContext.Response.StatusCode);
        problem.Extensions.TryAdd("code", name.Replace(' ', '_').ToLowerInvariant());
    }

    /// <summary>
    /// Ignores a caller's wish for another format than JSON, which the HTTP standard allows. ASP.NET Core would not write
    /// some errors for such a caller, and the refusal of too many requests would even turn into a 500.
    /// </summary>
    private static void UseOneFormat(this WebApplication app) => app.Use((context, next) =>
    {
        context.Request.Headers.Remove("Accept");
        return next(context);
    });

    /// <summary>
    /// Ends a request that takes too long with 504. The middleware of ASP.NET Core recognises that by an
    /// OperationCanceledException, but a cancelled SQL Server query ends in a SqlException, so this translates it.
    /// </summary>
    private static void UseTimeLimit(this WebApplication app)
    {
        app.UseRequestTimeouts();
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (Exception exception) when (exception is not OperationCanceledException && context.RequestAborted.IsCancellationRequested)
            {
                throw new OperationCanceledException("The request was cancelled.", exception, context.RequestAborted);
            }
        });
    }

    private static void UseResponseHeaders(this WebApplication app) => app.Use((context, next) =>
    {
        // Set at the last moment, because an error response starts with empty headers.
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            // Answers hold tokens or one user's view of the data, so nothing may keep a copy.
            headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
        return next(context);
    });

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
