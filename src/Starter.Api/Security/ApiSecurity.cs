using Microsoft.AspNetCore.Authentication.JwtBearer;
using Starter.Application.Common.Security;
using Starter.Infrastructure.Authentication;

namespace Starter.Api.Security;

internal static class ApiSecurity
{
    /// <summary>What the API has on top of the shared token checks: its own key pair, roles and the current user.</summary>
    public static IServiceCollection AddApiSecurity(this IServiceCollection services)
    {
        // The API checks its own tokens, so unlike the other services it does not download the public key.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<TokenKeys>((options, keys) => options.TokenValidationParameters.IssuerSigningKey = keys.ValidationKey);

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthorizationPolicies.Administrators, policy => policy.RequireRole("Admin"))
            .AddPolicy(AuthorizationPolicies.ProjectCreators, policy => policy.RequireRole("Admin", "Manager"));

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        return services;
    }

    /// <summary>Publishes the public key at the usual address, for services that need to check tokens.</summary>
    public static void MapPublicKeys(this WebApplication app) =>
        app.MapGet("/.well-known/jwks.json", (TokenKeys keys) => Results.Json(keys.PublicKeySet))
            .AllowAnonymous()
            .ExcludeFromDescription();
}

/// <summary>
/// Coarse, role-based gates applied at the controller. Rules that depend on the specific project
/// or work item (owner, assignee) are enforced in the application services.
/// </summary>
public static class AuthorizationPolicies
{
    public const string Administrators = nameof(Administrators);
    public const string ProjectCreators = nameof(ProjectCreators);
}
