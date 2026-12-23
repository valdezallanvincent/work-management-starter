using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Starter.Domain.Users;

namespace Starter.IntegrationTests;

/// <summary>
/// Sends nonsense to every parameter and field in the API's own description. A client's mistake has to end in an
/// error for the client, in the standard format, and never in a failure of the server. New endpoints are covered
/// without a new test.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class HostileInputTests(ApiFactory factory) : IAsyncDisposable
{
    private static readonly string[] Texts =
    [
        "", " ", "-1", "0", "2147483647", "99999999999999999999", "1.5", "abc", "a\0b", "%", "' OR 1=1 --", "😀",
        "0001-01-01", "9999-12-31", "2026-02-30", Guid.Empty.ToString(), new('x', 3000),
    ];

    private static readonly string[] JsonValues =
        [.. Texts.Select(text => JsonSerializer.Serialize(text)), "\"\\ud800\"", "null", "true", "-1", "1e308", "[]", "{}"];

    private static readonly string[] Bodies = ["", "null", "[]", "5", "{", "{}", new('[', 200)];

    private readonly WordEmbeddings _embeddings = new();
    private WebApplicationFactory<Program>? _api;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        _embeddings.Dispose();
    }

    [Fact]
    public async Task Hostile_input_never_causes_a_server_error()
    {
        // Development, because only then the API describes itself. AI on, to include the assistant.
        _api = factory.WithWebHostBuilder(builder => builder
            .UseEnvironment("Development")
            .UseSetting("ConnectionStrings:Database", factory.ConnectionString("HostileInput"))
            .UseSetting("Database:SeedDevelopmentData", "false")
            .UseFakeModels(_embeddings)
            .UseSetting("RateLimiting:AssistantPermitsPerMinute", "10000"));
        using var client = await ApiFactory.SignInAsync(await ApiFactory.CreateUserAsync(_api.Services, UserRole.Admin), _api.CreateClient());
        var user = await ApiFactory.CreateUserAsync(_api.Services, UserRole.Member);
        var project = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id);
        var sent = 0;
        List<string> failures = [];

        foreach (var endpoint in await GetEndpointsAsync(client))
        {
            foreach (var text in Texts)
            {
                foreach (var name in endpoint.QueryParameters)
                {
                    await SendAsync(endpoint, $"{RealUrl(endpoint.Path)}?{name}={Uri.EscapeDataString(text)}");
                }

                // The test server cannot pass on a path with a null character. The real one refuses it by itself.
                foreach (var name in text.Contains('\0') ? [] : endpoint.PathParameters)
                {
                    await SendAsync(endpoint, RealUrl(endpoint.Path.Replace($"{{{name}}}", Uri.EscapeDataString(text), StringComparison.Ordinal)));
                }
            }

            foreach (var field in endpoint.Fields)
            {
                foreach (var value in JsonValues)
                {
                    await SendAsync(endpoint, RealUrl(endpoint.Path), await BodyAsync(endpoint, field, value));
                }
            }

            foreach (var body in endpoint.Fields.Length > 0 ? Bodies : [])
            {
                await SendAsync(endpoint, RealUrl(endpoint.Path), body);
            }
        }

        Assert.Empty(failures);
        Assert.True(sent > 1000, $"Only {sent} requests were sent.");

        async Task SendAsync(Endpoint endpoint, string url, string? body = null)
        {
            using var request = new HttpRequestMessage(endpoint.Method, url);
            request.Content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");
            request.Headers.Accept.ParseAdd(sent % 2 == 0 ? "application/json" : "text/html");
            using var response = await client.SendAsync(request, Ct);
            sent++;
            var format = response.Content.Headers.ContentType?.MediaType;
            if (response.StatusCode >= HttpStatusCode.InternalServerError
                || (response.StatusCode >= HttpStatusCode.BadRequest && format != "application/problem+json"))
            {
                failures.Add($"{(int)response.StatusCode} {format} for {endpoint.Method} {url} {body}");
            }
        }

        string RealUrl(string path) => path
            .Replace("{projectId}", $"{project.Id}", StringComparison.Ordinal)
            .Replace("{id}", $"{(path.Contains("/projects/") ? project.Id : path.Contains("/users/") ? user.Id : item.Id)}", StringComparison.Ordinal)
            .Replace("{commentId}", $"{Guid.NewGuid()}", StringComparison.Ordinal);

        // The other fields are right, so that a hostile value is not hidden behind an error about them.
        async Task<string> BodyAsync(Endpoint endpoint, string hostileField, string hostileValue)
        {
            var version = endpoint.Fields.Contains("rowVersion")
                ? (await client.GetFromJsonAsync<JsonElement>(string.Join('/', RealUrl(endpoint.Path).Split('/').Take(5)), Ct)).GetProperty("rowVersion").GetRawText()
                : null;
            return $"{{{string.Join(',', endpoint.Fields.Select(field => $"\"{field}\":{(field == hostileField ? hostileValue : ValueFor(field))}"))}}}";

            string ValueFor(string field) => field switch
            {
                "rowVersion" => version!,
                "projectId" => $"\"{project.Id}\"",
                "ownerId" or "assigneeId" => $"\"{user.Id}\"",
                "key" => $"\"{ApiFactory.UniqueKey()}\"",
                "email" => $"\"{Guid.NewGuid():N}@example.test\"",
                "role" => "\"Member\"",
                "isActive" => "true",
                "priority" => "\"High\"",
                "status" => "\"InProgress\"",
                "dueDate" => "\"2027-01-31\"",
                _ => "\"Long enough for a password\"",
            };
        }
    }

    private static async Task<List<Endpoint>> GetEndpointsAsync(HttpClient client)
    {
        var description = await client.GetFromJsonAsync<JsonElement>("/api/openapi/v1.json", Ct);
        var schemas = description.GetProperty("components").GetProperty("schemas");

        return description.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(operation => new Endpoint(
                HttpMethod.Parse(operation.Name),
                path.Name,
                ParametersIn("query", operation.Value),
                ParametersIn("path", operation.Value),
                FieldsOf(operation.Value))))
            .ToList();

        static string[] ParametersIn(string place, JsonElement operation) => operation.TryGetProperty("parameters", out var parameters)
            ? [.. parameters.EnumerateArray().Where(p => p.GetProperty("in").GetString() == place).Select(p => p.GetProperty("name").GetString()!)]
            : [];

        string[] FieldsOf(JsonElement operation) => operation.TryGetProperty("requestBody", out var body)
            ? [.. schemas
                .GetProperty(body.GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!.Split('/')[^1])
                .GetProperty("properties").EnumerateObject().Select(property => property.Name)]
            : [];
    }

    private sealed record Endpoint(HttpMethod Method, string Path, string[] QueryParameters, string[] PathParameters, string[] Fields);
}
