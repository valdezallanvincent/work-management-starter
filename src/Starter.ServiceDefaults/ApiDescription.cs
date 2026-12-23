using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Starter.ServiceDefaults;

/// <summary>Describes the endpoints in the OpenAPI format, with a page (Swagger UI) to read and try them.</summary>
internal static class ApiDescription
{
    private const string AccessToken = "AccessToken";

    // Shown at the top of the page. The meaning of a status code is the same for every endpoint.
    private const string Introduction = """
        Sign in with `POST /api/v1/auth/login`. Send the `accessToken` you get with every other request, in the
        header `Authorization: Bearer <token>`. On this page, the **Authorize** button does that for you.

        Errors are `application/problem+json` (RFC 9457). Their `code` is for programs and does not change. Their
        `traceId` finds the request in the logs.

        | Status | Meaning |
        | --- | --- |
        | 400 | The request is not valid. `errors` names the fields. |
        | 401 | The access token is missing or has expired. |
        | 403 | This user may not do this. |
        | 404 | It does not exist. |
        | 409 | Someone else has changed it in the meantime, or it exists already. |
        | 422 | A business rule does not allow it. `code` tells which one. |
        | 429 | Too many requests. The header `Retry-After` tells how many seconds to wait. |
        | 503 | Something the application depends on, such as the AI model, is not available. |
        """;

    public static IApiVersioningBuilder AddApiDescription(this IApiVersioningBuilder versioning) => versioning.AddOpenApi(options =>
    {
        options.Document.AddDocumentTransformer(DescribeApiAsync);
        options.Document.AddOperationTransformer(DescribeOperationAsync);
        options.Document.AddSchemaTransformer(DescribeLengthAsync);
    });

    /// <summary>Below /api, because that is what the web server passes on.</summary>
    public static void UseApiDescription(this WebApplication app)
    {
        app.MapOpenApi("/api/openapi/{documentName}.json").WithDocumentPerVersion().AllowAnonymous();
        app.UseSwaggerUI(options =>
        {
            options.RoutePrefix = "api/docs";
            options.DocumentTitle = "API documentation";
            foreach (var version in app.DescribeApiVersions())
            {
                options.SwaggerEndpoint($"/api/openapi/{version.GroupName}.json", version.GroupName);
            }
        });
    }

    private static Task DescribeApiAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info.Title = "Work Management API";
        document.Info.Description = Introduction;
        // The application does not know under which address it is published. Without one, clients use that of this document.
        document.Servers?.Clear();
        document.AddComponent(AccessToken, new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" });
        return Task.CompletedTask;
    }

    private static async Task DescribeOperationAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var document = context.Document!;
        document.AddComponent(nameof(Error), await context.GetOrCreateSchemaAsync(typeof(Error), null, cancellationToken));
        operation.Responses ??= [];
        operation.Responses["default"] = new OpenApiResponse
        {
            Description = "An error. The table at the top explains the status codes.",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/problem+json"] = new() { Schema = new OpenApiSchemaReference(nameof(Error), document) },
            },
        };

        // The API accepts any spelling. The description uses the same one as for fields.
        foreach (var parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
        {
            parameter.Name = JsonNamingPolicy.CamelCase.ConvertName(parameter.Name!);
        }

        if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(AccessToken, document)] = [] }];
        }
    }

    /// <summary>The requests are records, with their limits on the constructor parameters. The generator looks only at properties.</summary>
    private static Task DescribeLengthAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        var attributes = context.JsonPropertyInfo?.AssociatedParameter?.AttributeProvider?.GetCustomAttributes(typeof(StringLengthAttribute), inherit: false);
        if (attributes is [StringLengthAttribute limit])
        {
            schema.MinLength = limit.MinimumLength > 0 ? limit.MinimumLength : null;
            schema.MaxLength = limit.MaximumLength;
        }

        return Task.CompletedTask;
    }

    /// <summary>What the body of an error looks like. Only for the description: the code itself uses ProblemDetails.</summary>
    private sealed record Error(string Type, string Title, int Status, string Code, string TraceId, string? Detail = null, string? Instance = null, IDictionary<string, string[]>? Errors = null);
}
