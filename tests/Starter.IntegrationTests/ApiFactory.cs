using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Starter.Application.Common.Security;
using Starter.Domain.Users;
using Starter.Infrastructure.Messaging;
using Starter.Infrastructure.Persistence;
using Testcontainers.MsSql;

namespace Starter.IntegrationTests;

/// <summary>
/// One SQL Server container per test run, shared by every test class in the collection. Tests create
/// their own users and projects with unique keys, so they do not depend on each other or on order.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "integration-test-password";

    private readonly string _privateKey = NewPrivateKey();
    private readonly MsSqlContainer _database = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest").Build();

    public async ValueTask InitializeAsync()
    {
        await _database.StartAsync();
        // Creating the client builds the host, which applies migrations (Database:ApplyMigrationsOnStartup).
        CreateClient().Dispose();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Database", ConnectionString("StarterTests"));
        builder.UseSetting("Jwt:PrivateKey", _privateKey);
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
        builder.UseSetting("Caching:Provider", "Memory");
        // The outbox dispatcher is driven explicitly by tests so assertions are deterministic.
        builder.UseSetting("Messaging:Enabled", "false");
        builder.UseSetting("RateLimiting:AuthenticationPermitsPerMinute", "1000");
        builder.UseSetting("RateLimiting:ApiPermitsPerMinute", "10000");
    }

    /// <summary>For tests that need a database of their own on the shared server.</summary>
    public string ConnectionString(string database) =>
        _database.GetConnectionString().Replace("Database=master", $"Database={database}", StringComparison.Ordinal);

    public static string NewPrivateKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Convert.ToBase64String(key.ExportPkcs8PrivateKey());
    }

    /// <summary>Cookies are marked Secure, so the client uses an https base address (TestServer ignores the scheme).</summary>
    public HttpClient CreateHttpsClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });

    public Task<User> CreateUserAsync(UserRole role, string? email = null) => CreateUserAsync(Services, role, email);

    public static async Task<User> CreateUserAsync(IServiceProvider services, UserRole role, string? email = null)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StarterDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        var user = User.Create(email ?? $"{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@example.test", $"{role} {Random.Shared.Next(1000)}", role, "pending");
        user.ChangePasswordHash(hasher.Hash(user, Password));
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public Task<HttpClient> SignInAsync(User user) => SignInAsync(user, CreateHttpsClient());

    public static async Task<HttpClient> SignInAsync(User user, HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = Password });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<TokenResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.AccessToken);
        return client;
    }

    public Task<T> WithDbAsync<T>(Func<StarterDbContext, Task<T>> query) => Services.WithDbAsync(query);

    public static string UniqueKey() => "T" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();

    public sealed record TokenResponse(string AccessToken, DateTimeOffset ExpiresAtUtc);
}

internal static class ServiceProviderExtensions
{
    public static async Task<T> WithDbAsync<TContext, T>(this IServiceProvider services, Func<TContext, Task<T>> query)
        where TContext : DbContext
    {
        await using var scope = services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<TContext>());
    }

    public static async Task DrainOutboxAsync(this IServiceProvider services, CancellationToken cancellationToken)
    {
        while (await services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(cancellationToken) > 0)
        {
        }
    }
}

[CollectionDefinition(Name)]
public sealed class ApiTestGroup : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}
