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
/// In-process limits: each instance counts on its own, so the effective limit scales with the
/// instance count. A gateway or Redis-backed limiter is needed for exact global limits.
/// </summary>
internal static class RateLimiting
{
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>() ?? new RateLimitingOptions();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Login is partitioned by client IP: it is the brute-force target and the caller is not yet authenticated.
            options.AddPolicy(RateLimitPolicies.Authentication, context => FixedWindowPerMinute(ClientAddress(context), settings.AuthenticationPermitsPerMinute));

            // Each question costs a model call, so it has a much lower limit per user than the rest of the API.
            options.AddPolicy(RateLimitPolicies.Assistant, context => FixedWindowPerMinute(User(context) ?? "anonymous", settings.AssistantPermitsPerMinute));

            // Everything else is partitioned by user, falling back to IP for anonymous calls.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetTokenBucketLimiter(User(context) ?? ClientAddress(context), _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = settings.ApiPermitsPerMinute,
                    TokensPerPeriod = settings.ApiPermitsPerMinute,
                    ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));

            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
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

    private static RateLimitPartition<string> FixedWindowPerMinute(string partition, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(partition, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });

    private static string? User(HttpContext context) => context.User.FindFirst("sub")?.Value;

    private static string ClientAddress(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
