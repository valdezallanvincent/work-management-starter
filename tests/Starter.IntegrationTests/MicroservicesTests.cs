using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Starter.Assistant;
using Starter.Domain.Users;
using Starter.Messaging;
using Starter.Notifications;

namespace Starter.IntegrationTests;

/// <summary>
/// The API without its modules, and both services with a database each. Only the broker is a stand-in;
/// the smoke test of the Compose setup covers the real one.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class MicroservicesTests : IAsyncDisposable
{
    private readonly WordEmbeddings _embeddings = new();
    private readonly WebApplicationFactory<Program> _api;
    private readonly WebApplicationFactory<Notifications.Service.Program> _notifications;
    private readonly WebApplicationFactory<Assistant.Service.Program> _assistant;

    public MicroservicesTests(ApiFactory factory)
    {
        _api = factory.WithWebHostBuilder(builder => builder
            .UseSetting("ConnectionStrings:Database", factory.ConnectionString("MicroserviceApiTests"))
            .UseSetting("Modules:Notifications", "false")
            .UseSetting("Modules:Assistant", "false")
            .UseSetting("Messaging:Transport", nameof(MessageTransport.AzureServiceBus))
            .UseSetting("Messaging:ServiceBus:ConnectionString", "unused")
            .UseSetting("Ai:Enabled", "true")
            .ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<IMessageTransport>(_ => new FakeTopic(_notifications!.Services, _assistant!.Services)))));

        _notifications = new WebApplicationFactory<Notifications.Service.Program>()
            .WithWebHostBuilder(builder => ConfigureService(builder, factory.ConnectionString("NotificationsServiceTests")));
        _assistant = new WebApplicationFactory<Assistant.Service.Program>()
            .WithWebHostBuilder(builder => ConfigureService(builder.UseFakeModels(_embeddings), factory.ConnectionString("AssistantServiceTests")));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _notifications.DisposeAsync();
        await _assistant.DisposeAsync();
        await _api.DisposeAsync();
        _embeddings.Dispose();
    }

    [Fact]
    public async Task Services_work_from_messages_alone_and_accept_the_tokens_of_the_api()
    {
        var manager = await ApiFactory.CreateUserAsync(_api.Services, UserRole.Manager);
        var assignee = await ApiFactory.CreateUserAsync(_api.Services, UserRole.Member);
        using var client = await SignInAsync(manager);
        var project = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id, "Pilot new scanners", assignee.Id);
        await client.PostAsJsonAsync($"/api/v1/work-items/{item.Id}/comments", new { body = "Waiting for firmware" }, Ct);

        await _api.Services.DrainOutboxAsync(Ct);
        await _assistant.Services.IndexAsync(Ct);

        using var assigneeClient = await SignInAsync(assignee);
        using var notifications = WithTokenOf(assigneeClient, _notifications.CreateClient());
        var notification = Assert.Single((await (await notifications.GetAsync("/api/v1/notifications", Ct)).ReadAsync<NotificationListDto>()).Items);
        Assert.Equal($"{manager.DisplayName} assigned you \"Pilot new scanners\".", notification.Message);

        using var assistant = WithTokenOf(client, _assistant.CreateClient());
        Assert.True((await (await assistant.GetAsync("/api/v1/assistant", Ct)).ReadAsync<AssistantStatusDto>()).Enabled);
        var similar = await assistant.PostAsJsonAsync("/api/v1/assistant/similar-work-items", new { projectId = project.Id, title = "Pilot scanners" }, Ct);
        var match = Assert.Single(await similar.ReadAsync<List<SimilarWorkItemDto>>());
        Assert.Equal((item.Id, assignee.DisplayName), (match.Id, match.AssigneeName));
        var answer = await assistant.PostAsJsonAsync($"/api/v1/assistant/projects/{project.Id}/questions", new { question = "Waiting for firmware" }, Ct);
        Assert.True(Assert.Single((await answer.ReadAsync<ProjectAnswerDto>()).Sources).IsComment);
    }

    [Fact]
    public async Task The_api_leaves_the_modules_to_the_services()
    {
        using var client = await SignInAsync(await ApiFactory.CreateUserAsync(_api.Services, UserRole.Member));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/notifications", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/assistant", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/dashboard", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_api_publishes_only_the_public_half_of_its_key()
    {
        using var client = _api.CreateClient();

        var json = await client.GetStringAsync("/.well-known/jwks.json", Ct);

        var key = Assert.Single(new JsonWebKeySet(json).Keys);
        Assert.False(key.HasPrivateKey);
        Assert.Equal(("EC", "ES256", "P-256"), (key.Kty, key.Alg, key.Crv));
    }

    [Fact]
    public async Task Services_refuse_tokens_that_the_api_did_not_sign()
    {
        using var api = _api.CreateClient();
        var publicKeys = await api.GetStringAsync("/.well-known/jwks.json", Ct);
        var keyId = new JsonWebKeySet(publicKeys).Keys.Single().Kid;
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // The public key is known to everyone. Used as a shared secret, it must not get anyone in.
        var publicKeyAsSecret = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(publicKeys)) { KeyId = keyId };

        using var client = _notifications.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, await GetWithAsync(null));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetWithAsync(new SigningCredentials(new ECDsaSecurityKey(otherKey) { KeyId = keyId }, SecurityAlgorithms.EcdsaSha256)));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetWithAsync(new SigningCredentials(publicKeyAsSecret, SecurityAlgorithms.HmacSha256)));

        async Task<HttpStatusCode> GetWithAsync(SigningCredentials? credentials)
        {
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = "starter-api",
                Audience = "starter-client",
                Expires = DateTime.UtcNow.AddMinutes(5),
                Subject = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString())]),
                SigningCredentials = credentials,
            });
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return (await client.GetAsync("/api/v1/notifications", Ct)).StatusCode;
        }
    }

    [Fact]
    public async Task A_service_is_ready_only_with_its_database_and_the_public_key()
    {
        using var client = _notifications.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", Ct)).StatusCode);

        await using var withoutKeys = _notifications.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = new NoApi())));
        using var lonely = withoutKeys.CreateClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await lonely.GetAsync("/health/ready", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lonely.GetAsync("/health/live", Ct)).StatusCode);
    }

    private void ConfigureService(IWebHostBuilder builder, string connectionString) => builder
        .UseEnvironment("Testing")
        .UseSetting("ConnectionStrings:Database", connectionString)
        .UseSetting("Database:ApplyMigrationsOnStartup", "true")
        .UseSetting("Messaging:Enabled", "false")
        .UseSetting("Messaging:ServiceBus:ConnectionString", "unused")
        .UseSetting("Jwt:KeysUrl", "http://api/.well-known/jwks.json")
        .ConfigureTestServices(services => services.Configure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = _api.Server.CreateHandler()));

    private Task<HttpClient> SignInAsync(User user) =>
        ApiFactory.SignInAsync(user, _api.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));

    private static HttpClient WithTokenOf(HttpClient signedIn, HttpClient client)
    {
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    /// <summary>Passes each message to the services that subscribed to it, as the topic would.</summary>
    private sealed class FakeTopic(params IServiceProvider[] services) : IMessageTransport
    {
        public async Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
        {
            foreach (var subscriber in services.SelectMany(s => s.GetServices<IMessageSubscriber>()).Where(s => s.MessageTypes.Contains(message.Type)))
            {
                await subscriber.ConsumeAsync(new IncomingMessage(message.Id, message.Type, message.Payload, message.CorrelationId, message.Attempt), cancellationToken);
            }
        }
    }

    private sealed class NoApi : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }
}
