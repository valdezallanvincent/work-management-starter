using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Starter.Domain.Users;

namespace Starter.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class HostingTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Readiness_reports_the_database_check()
    {
        using var client = factory.CreateHttpsClient();

        var response = await client.GetAsync("/health/ready", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"database\"", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_attempts_are_rate_limited_per_client()
    {
        using var limited = factory.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:AuthenticationPermitsPerMinute", "3"));
        using var client = limited.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var credentials = new { email = "nobody@example.test", password = "irrelevant-password" };

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await client.PostAsJsonAsync("/api/v1/auth/login", credentials, Ct)).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task Answers_are_not_stored_and_errors_keep_the_security_headers()
    {
        using var client = await factory.SignInAsync(await factory.CreateUserAsync(UserRole.Member));

        foreach (var (path, status) in new[] { ("/api/v1/projects", HttpStatusCode.OK), ($"/api/v1/projects/{Guid.NewGuid()}", HttpStatusCode.NotFound) })
        {
            var response = await client.GetAsync(path, Ct);

            Assert.Equal(status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        }
    }

    [Theory]
    [InlineData("POST", "/api/v1/projects", "{}", "application/json", 400, "bad_request")]
    [InlineData("POST", "/api/v1/projects", "{ not json", "application/json", 400, "bad_request")]
    [InlineData("POST", "/api/v1/projects", "name=test", "text/plain", 415, "unsupported_media_type")]
    [InlineData("POST", "/api/v1/notifications/11111111-1111-1111-1111-111111111111/read", "", "application/json", 404, "not_found")]
    [InlineData("PUT", "/api/v1/projects", "{}", "application/json", 405, "method_not_allowed")]
    [InlineData("POST", "/api/v9/projects", "{}", "application/json", 404, "not_found")]
    [InlineData("POST", "/api/v1/auth/login", """{"email":"nobody@example.test","password":"irrelevant-password"}""", "application/json", 401, "authentication_failed")]
    public async Task Every_kind_of_error_has_the_standard_format(string method, string path, string body, string mediaType, int status, string code)
    {
        using var client = await factory.SignInAsync(await factory.CreateUserAsync(UserRole.Manager));

        // There is no other format, also not for a caller who asks for one.
        foreach (var accept in new[] { "application/json", "text/html" })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
            request.Headers.Accept.ParseAdd(accept);

            var response = await client.SendAsync(request, Ct);

            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var problem = await response.ReadAsync<ProblemResponse>();
            Assert.Equal((status, code), (problem.Status, problem.Code));
        }
    }

    [Fact]
    public async Task Too_many_requests_are_refused_for_an_unknown_address_as_well()
    {
        using var limited = factory.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:ApiPermitsPerMinute", "1"));
        using var client = limited.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        await client.GetAsync("/api/nothing", Ct);
        var response = await client.GetAsync("/api/nothing", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("rate_limited", (await response.ReadAsync<ProblemResponse>()).Code);
    }

    /// <summary>The test server has no such limit, so this one starts the real web server.</summary>
    [Fact]
    public async Task A_request_that_is_too_large_is_refused_before_it_is_read()
    {
        await using var server = factory.WithWebHostBuilder(builder => builder.UseUrls("http://127.0.0.1:0"));
        server.UseKestrel();
        using var client = server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login");
        request.Content = JsonContent.Create(new { email = "nobody@example.test", password = new string('x', 1024 * 1024) });
        request.Headers.ExpectContinue = true;

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("bad_request", (await response.ReadAsync<ProblemResponse>()).Code);
        Assert.False(response.Headers.Contains("Server"));
    }

    [Fact]
    public async Task A_request_that_takes_too_long_is_given_up()
    {
        await using var impatient = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<RequestTimeoutOptions>(options => options.DefaultPolicy = new RequestTimeoutPolicy { Timeout = TimeSpan.FromSeconds(1) })));
        using var client = await ApiFactory.SignInAsync(await factory.CreateUserAsync(UserRole.Member), impatient.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));

        // Someone else is changing the table, so the query has to wait.
        var response = await factory.WithDbAsync(async db =>
        {
            await db.Database.OpenConnectionAsync(Ct);
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "BEGIN TRANSACTION; ALTER TABLE Projects ADD Unfinished int NULL;";
            await command.ExecuteNonQueryAsync(Ct);
            var answer = await client.GetAsync("/api/v1/projects", Ct);
            command.CommandText = "ROLLBACK";
            await command.ExecuteNonQueryAsync(Ct);
            return answer;
        });

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("gateway_timeout", (await response.ReadAsync<ProblemResponse>()).Code);
    }

    [Fact]
    public async Task Unexpected_routes_do_not_leak_details()
    {
        using var client = factory.CreateHttpsClient();

        var response = await client.GetAsync("/api/v1/does-not-exist", Ct);

        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }
}
