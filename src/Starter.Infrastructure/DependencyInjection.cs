using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Starter.Application.Authentication;
using Starter.Application.Comments;
using Starter.Application.Common.Caching;
using Starter.Application.Common.Persistence;
using Starter.Application.Common.Security;
using Starter.Application.Projects;
using Starter.Application.Users;
using Starter.Application.WorkItems;
using Starter.Domain.Users;
using Starter.Infrastructure.Authentication;
using Starter.Infrastructure.Caching;
using Starter.Infrastructure.Messaging;
using Starter.Infrastructure.Persistence;
using Starter.Infrastructure.Persistence.Interceptors;
using Starter.Infrastructure.Persistence.Repositories;
using Starter.Infrastructure.Persistence.Seeding;
using Starter.Messaging;

namespace Starter.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);

        AddPersistence(services, configuration);
        AddAuthentication(services);
        AddCaching(services, configuration);
        AddOutbox(services, configuration);

        return services;
    }

    private static void AddPersistence(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Database")
            ?? throw new InvalidOperationException("Connection string 'Database' is not configured.");

        services.AddOptions<DatabaseOptions>().BindConfiguration(DatabaseOptions.SectionName);
        services.AddOptions<SeedOptions>().BindConfiguration(SeedOptions.SectionName);

        services.AddScoped<AuditingInterceptor>();
        services.AddScoped<DomainEventOutboxInterceptor>();

        services.AddDbContext<StarterDbContext>((provider, options) =>
        {
            options.UseSqlServer(connectionString, sql =>
            {
                sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null);
                sql.MigrationsHistoryTable("__EFMigrationsHistory");
            });

            // Audit values are applied before outbox rows are added, so the order matters only for readability.
            options.AddInterceptors(
                provider.GetRequiredService<AuditingInterceptor>(),
                provider.GetRequiredService<DomainEventOutboxInterceptor>());
        });

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IWorkItemRepository, WorkItemRepository>();
        services.AddScoped<ICommentRepository, CommentRepository>();
        services.AddScoped<DevelopmentDataSeeder>();

        services.AddHealthChecks().AddDbContextCheck<StarterDbContext>("database", tags: ["ready"]);
    }

    private static void AddAuthentication(IServiceCollection services)
    {
        services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => TokenKeys.IsValid(o.PrivateKey), "Jwt:PrivateKey must be an EC P-256 private key in PKCS#8 format, base64 on one line. scripts/new-env creates one.")
            .ValidateOnStart();
        services.AddOptions<AuthenticationOptions>().BindConfiguration(AuthenticationOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();

        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<TokenKeys>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
    }

    private static void AddCaching(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CachingOptions>().BindConfiguration(CachingOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        var caching = configuration.GetSection(CachingOptions.SectionName).Get<CachingOptions>() ?? new CachingOptions();

        if (caching.Provider == CacheProvider.Redis)
        {
            var redis = configuration.GetConnectionString("Redis")
                ?? throw new InvalidOperationException("Caching:Provider is Redis but connection string 'Redis' is not configured.");

            services.AddStackExchangeRedisCache(options =>
            {
                options.ConfigurationOptions = StackExchange.Redis.ConfigurationOptions.Parse(redis);
                // Do not block startup or requests on an unreachable Redis; RedisAppCache falls back to the database.
                options.ConfigurationOptions.AbortOnConnectFail = false;
                // It keeps trying in the background. More tries here would only make the first request wait longer.
                options.ConfigurationOptions.ConnectRetry = 1;
                options.ConfigurationOptions.ConnectTimeout = 2000;
                options.ConfigurationOptions.SyncTimeout = 1000;
                options.ConfigurationOptions.AsyncTimeout = 1000;
            });
            services.AddSingleton<IAppCache, RedisAppCache>();
            services.AddHealthChecks().AddCheck<DistributedCacheHealthCheck>("redis", tags: ["ready"]);
        }
        else
        {
            services.AddMemoryCache(options => options.SizeLimit = null);
            services.AddSingleton<IAppCache, MemoryAppCache>();
        }
    }

    /// <summary>The sending side of messaging. AddMessaging in Starter.Messaging adds the transport.</summary>
    private static void AddOutbox(IServiceCollection services, IConfiguration configuration)
    {
        var content = configuration.GetSection(ContentSyncOptions.SectionName).Get<ContentSyncOptions>() ?? new ContentSyncOptions();
        var messaging = configuration.GetSection(MessagingOptions.SectionName).Get<MessagingOptions>() ?? new MessagingOptions();

        services.AddSingleton(new OutboxEvents(contentIsWanted: content.Enabled));
        services.AddScoped<ContentReader>();
        services.AddScoped<MessageFactory>();
        services.AddSingleton<OutboxProcessor>();
        services.AddSingleton<ContentSyncService>();

        if (!messaging.Enabled)
        {
            return;
        }

        services.AddHostedService(provider => provider.GetRequiredService<OutboxProcessor>());
        if (content is { Enabled: true, SyncOnStartup: true })
        {
            services.AddHostedService(provider => provider.GetRequiredService<ContentSyncService>());
        }
    }
}
