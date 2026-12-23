using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Starter.ServiceDefaults;

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public int AuthenticationPermitsPerMinute { get; set; } = 10;

    public int ApiPermitsPerMinute { get; set; } = 300;

    public int AssistantPermitsPerMinute { get; set; } = 10;
}

public static class RateLimitPolicies
{
    public const string Authentication = "authentication";
    public const string Assistant = "assistant";
}

/// <summary>
/// How often one client may call the API. The counts are shared between all copies of the application when there is
/// a Redis connection, see <see cref="PerMinuteLimiter"/>.
/// </summary>
internal static class RateLimiting
{
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>() ?? new RateLimitingOptions();
        var redis = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redis))
        {
            services.AddSingleton(provider => ActivatorUtilities.CreateInstance<RedisCounter>(provider, redis));
        }

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Login is limited per IP address: it is the brute-force target and the caller is not yet known.
            options.AddPolicy(RateLimitPolicies.Authentication, context => PerMinute(context, "login", ClientAddress(context), settings.AuthenticationPermitsPerMinute));

            // Each question costs a model call, so it has a much lower limit per user than the rest of the API.
            options.AddPolicy(RateLimitPolicies.Assistant, context => PerMinute(context, "assistant", User(context) ?? "anonymous", settings.AssistantPermitsPerMinute));

            // Everything together is limited per user, or per IP address for anonymous calls.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                PerMinute(context, "all", User(context) ?? ClientAddress(context), settings.ApiPermitsPerMinute));

            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                var problems = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
                await problems.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many requests",
                        Detail = "The request rate limit was exceeded. Try again later.",
                        Extensions = { ["code"] = "rate_limited" },
                    },
                });
            };
        });

        return services;
    }

    private static RateLimitPartition<string> PerMinute(HttpContext context, string limit, string client, int permits) =>
        RateLimitPartition.Get($"{limit}:{client}", key => new PerMinuteLimiter(
            key,
            permits,
            context.RequestServices.GetService<RedisCounter>(),
            context.RequestServices.GetRequiredService<TimeProvider>()));

    private static string? User(HttpContext context) => context.User.FindFirst("sub")?.Value;

    private static string ClientAddress(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
