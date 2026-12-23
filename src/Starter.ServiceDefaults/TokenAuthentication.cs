using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Starter.ServiceDefaults;

public sealed class TokenValidationOptions
{
    public const string SectionName = "Jwt";

    [Required]
    public string Issuer { get; set; } = null!;

    [Required]
    public string Audience { get; set; } = null!;

    /// <summary>
    /// Where a separate service downloads the public keys from. The API leaves this empty, because it
    /// holds the key pair itself.
    /// </summary>
    public string? KeysUrl { get; set; }
}

/// <summary>
/// Checks access tokens. They are signed with a private key that only the API has and checked with the
/// matching public key, so a service that can check a token still cannot create one.
/// </summary>
public static class TokenAuthentication
{
    public const string RoleClaimType = "role";

    private static readonly TimeSpan KeysTimeout = TimeSpan.FromSeconds(10);

    internal static IServiceCollection AddTokenAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TokenValidationOptions>().BindConfiguration(TokenValidationOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        // Configured through options so values are read after user secrets and environment variables are
        // applied, and so tests can override them.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<TokenValidationOptions>>((options, token) =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = token.Value.Issuer,
                    ValidAudience = token.Value.Audience,
                    // Naming the one accepted algorithm rejects tokens that claim another, such as "none".
                    ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = JwtRegisteredClaimNames.Name,
                    RoleClaimType = RoleClaimType,
                };
            })
            .PostConfigure<IOptions<TokenValidationOptions>>((options, token) =>
            {
                if (token.Value.KeysUrl is { Length: > 0 } keysUrl)
                {
                    // Downloads the keys once, keeps them, and downloads again when a token names a key it
                    // does not know. That is what lets the API change its key without touching the services.
                    var http = new HttpClient(options.BackchannelHttpHandler ?? new HttpClientHandler()) { Timeout = KeysTimeout };
                    var retriever = new HttpDocumentRetriever(http) { RequireHttps = !keysUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) };
                    options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(keysUrl, new KeySetRetriever(), retriever);
                }
            });

        if (!string.IsNullOrEmpty(configuration[$"{TokenValidationOptions.SectionName}:{nameof(TokenValidationOptions.KeysUrl)}"]))
        {
            services.AddHealthChecks().AddCheck<SigningKeysHealthCheck>("signing-keys", tags: ["ready"]);
        }

        // Every endpoint requires a signed-in user unless it opts out with [AllowAnonymous].
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        return services;
    }

    /// <summary>The signed-in user's id. Use only on endpoints that require authentication.</summary>
    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var id)
            ? id
            : throw new InvalidOperationException("There is no authenticated user.");

    /// <summary>Reads a plain JSON Web Key Set, the standard format for publishing public keys.</summary>
    private sealed class KeySetRetriever : IConfigurationRetriever<OpenIdConnectConfiguration>
    {
        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel)
        {
            var keySet = new JsonWebKeySet(await retriever.GetDocumentAsync(address, cancel));
            var configuration = new OpenIdConnectConfiguration { JsonWebKeySet = keySet };
            foreach (var key in keySet.GetSigningKeys())
            {
                configuration.SigningKeys.Add(key);
            }

            return configuration;
        }
    }

    /// <summary>A service that cannot get the keys would reject every user, so it should not receive traffic.</summary>
    private sealed class SigningKeysHealthCheck(IOptionsMonitor<JwtBearerOptions> options) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            var manager = options.Get(JwtBearerDefaults.AuthenticationScheme).ConfigurationManager;
            var keys = manager is null ? null : (await manager.GetConfigurationAsync(cancellationToken)).SigningKeys;
            return keys is { Count: > 0 }
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("No public keys to check access tokens with.");
        }
    }
}
