using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Starter.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ApiDescriptionTests(ApiFactory factory) : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _development = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _development.DisposeAsync();

    [Fact]
    public async Task Every_endpoint_is_described_with_its_result_its_errors_and_its_sign_in()
    {
        using var client = _development.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/api/openapi/v1.json", Ct);

        var operations = document.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(operation => (Path: path.Name, operation.Value)))
            .ToList();
        Assert.NotEmpty(operations);
        Assert.All(operations, operation =>
        {
            var responses = operation.Value.GetProperty("responses");
            Assert.Contains(responses.EnumerateObject(), response => response.Name.StartsWith('2'));
            Assert.True(responses.GetProperty("default").GetProperty("content").TryGetProperty("application/problem+json", out _));
            Assert.Equal(!operation.Path.StartsWith("/api/v1/auth/", StringComparison.Ordinal), operation.Value.TryGetProperty("security", out _));
            Assert.All(
                operation.Value.TryGetProperty("parameters", out var parameters) ? parameters.EnumerateArray() : [],
                parameter => Assert.Matches("^[a-z]", parameter.GetProperty("name").GetString()));
        });
    }

    [Fact]
    public async Task Types_are_described_the_way_they_are_sent()
    {
        using var client = _development.CreateClient();

        var schemas = (await client.GetFromJsonAsync<JsonElement>("/api/openapi/v1.json", Ct)).GetProperty("components").GetProperty("schemas");

        Assert.Equal(["Member", "Manager", "Admin"], schemas.GetProperty("UserRole").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal("integer", schemas.GetProperty("PagedResultOfUserDto").GetProperty("properties").GetProperty("page").GetProperty("type").GetString());
        Assert.Equal(200, schemas.GetProperty("CreateWorkItemRequest").GetProperty("properties").GetProperty("title").GetProperty("maxLength").GetInt32());
    }

    [Theory]
    [InlineData("/api/docs/index.html")]
    [InlineData("/api/openapi/v1.json")]
    public async Task The_description_is_there_only_during_development(string path)
    {
        using var development = _development.CreateClient();
        using var other = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await development.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync(path, Ct)).StatusCode);
    }
}
