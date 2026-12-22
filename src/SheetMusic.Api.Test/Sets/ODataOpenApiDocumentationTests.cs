using FluentAssertions;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Sets;

/// <summary>
/// The OData query parameters are bound from flat strings, but ApiExplorer sees <c>ODataQueryParams</c> as a
/// complex type. Left alone it documents either an object shaped parameter or one parameter per property,
/// making clients send serialized JSON such as <c>$orderBy=[{"field":"title","direction":0}]</c> instead
/// of the OData syntax the binder expects.
/// </summary>
[Collection(Collections.SetList)]
public class ODataOpenApiDocumentationTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly string[] UnsupportedParameters =
        ["queryParams", "query", "Top", "Skip", "OrderBy", "Filter", "Filter.Type", "Search", "Expand", "HasFilter", "HasSearch", "IsEmpty"];

    [Theory]
    [InlineData("2.0", "/sheetmusic/sets", "category", "$search $filter $orderby $top $skip $expand")]
    [InlineData("1.0", "/sheetmusic/sets", "category", "$search $filter $orderby $top $skip $expand")]
    [InlineData("1.0", "/categories", null, "$filter")]
    [InlineData("1.0", "/parts", null, "$filter $orderby $top $skip $expand")]
    [InlineData("1.0", "/projects", null, "$search $filter $orderby $top $skip")]
    public async Task OpenApiDocument_ShouldExposeFlatODataQueryParameters(string apiVersion, string path, string? unrelatedParameter, string supported)
    {
        using var document = await GetOpenApiDocumentAsync(apiVersion);

        var parameters = document.RootElement
            .GetProperty("paths")
            .GetProperty(path)
            .GetProperty("get")
            .GetProperty("parameters")
            .EnumerateArray()
            .ToList();

        var names = parameters.Select(p => p.GetProperty("name").GetString()).ToList();

        names.Where(n => n!.StartsWith('$')).Should().BeEquivalentTo(supported.Split(' '));
        names.Should().NotContain(UnsupportedParameters);
        names.Should().Contain("api-version", "parameters unrelated to OData must survive the filter");

        if (unrelatedParameter is not null)
            names.Should().Contain(unrelatedParameter, "parameters unrelated to OData must survive the filter");

        foreach (var parameter in parameters.Where(p => p.GetProperty("name").GetString()!.StartsWith('$')))
        {
            parameter.GetProperty("in").GetString().Should().Be("query");
            parameter.GetProperty("schema").TryGetProperty("$ref", out _).Should().BeFalse("the binder reads flat values, not objects");
        }
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task OpenApiDocument_ShouldNeverDocumentODataQueryParamsAsAnObject(string apiVersion)
    {
        using var document = await GetOpenApiDocumentAsync(apiVersion);

        var offenders = new List<string>();

        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                if (!operation.Value.TryGetProperty("parameters", out var parameters))
                    continue;

                var referencesODataQueryParams = parameters.EnumerateArray().Any(p =>
                    p.TryGetProperty("schema", out var schema)
                    && schema.TryGetProperty("$ref", out var reference)
                    && reference.GetString()?.EndsWith("ODataQueryParams") == true);

                if (referencesODataQueryParams)
                    offenders.Add($"{operation.Name.ToUpperInvariant()} {path.Name}");
            }
        }

        offenders.Should().BeEmpty();
    }

    [Theory]
    [InlineData("1.0", new[]
    {
        "get /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/pdf",
        "get /sheetmusic/sets/{setIdentifier}/zip"
    })]
    [InlineData("2.0", new[]
    {
        "post /token",
        "post /users/register",
        "get /users/password-requirements",
        "post /users/forgot-password",
        "post /users/reset-password",
        "get /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/pdf",
        "get /sheetmusic/sets/{setIdentifier}/zip",
        "get /organizations/by-slug/{slug}",
        "get /organizations/by-slug/{slug}/logo"
    })]
    public async Task OpenApiDocument_ShouldRequireLoginOnlyWhereTheEndpointDoes(string apiVersion, string[] anonymousOperations)
    {
        using var document = await GetOpenApiDocumentAsync(apiVersion);

        var operations = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .Select(operation => (Name: $"{operation.Name} {path.Name}", operation.Value)))
            .ToList();

        var unsecured = operations
            .Where(o => !o.Value.TryGetProperty("security", out var security)
                || !security.EnumerateArray().Any(requirement => requirement.TryGetProperty("oauth2", out _)))
            .Select(o => o.Name);

        unsecured.Should().BeEquivalentTo(anonymousOperations);
        document.RootElement.TryGetProperty("security", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("1.0", false)]
    [InlineData("2.0", true)]
    public async Task OpenApiDocument_ShouldOnlyContainOwnerIdsInV2(string apiVersion, bool expected)
    {
        using var document = await GetOpenApiDocumentAsync(apiVersion);
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        foreach (var (schema, property) in new[]
        {
            ("ApiSet", "organizationId"), ("ApiPart", "organizationId"),
            ("ApiCategory", "organizationId"), ("ApiProject", "bandId")
        })
        {
            schemas.GetProperty(schema).GetProperty("properties").TryGetProperty(property, out _)
                .Should().Be(expected, $"{schema}.{property}");
        }
    }

    [Theory]
    [InlineData("2.0", "AssignRoleRequest", "roleName")]
    [InlineData("2.0", "CreateOrganizationRequest", "name shortName slug")]
    [InlineData("2.0", "UpdateOrganizationRequest", "name shortName")]
    [InlineData("2.0", "UserRequest", "email password bandId")]
    [InlineData("2.0", "AddMemberRequest", "bandId")]
    [InlineData("2.0", "ForgotPasswordRequest", "email")]
    [InlineData("2.0", "ResetPasswordRequest", "email token newPassword")]
    [InlineData("2.0", "ChangePartRequest", "partIdentifier")]
    [InlineData("1.0", "CategoryRequest", "name")]
    [InlineData("1.0", "SetRequest", "title")]
    [InlineData("1.0", "SetAgentQuestionRequest", "setName question")]
    [InlineData("1.0", "AssignCategoryRequest", "categoryIdentifier")]
    [InlineData("1.0", "SetCollectionRequest", "setIdentifiers")]
    [InlineData("1.0", "PartRequest", "name sortOrder indexable")]
    [InlineData("1.0", "NewProjectRequest", "name")]
    [InlineData("1.0", "UpdateProjectRequest", "name")]
    public async Task OpenApiDocument_ShouldMarkEnforcedRequestFieldsAsRequired(string apiVersion, string schemaName, string required)
    {
        using var document = await GetOpenApiDocumentAsync(apiVersion);
        var schema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(schemaName);

        schema.GetProperty("required").EnumerateArray().Select(r => r.GetString())
            .Should().BeEquivalentTo(required.Split(' '));
    }

    [Theory]
    [InlineData("1.0", "/sheetmusic/sets/{identifier}", "post", "file")]
    [InlineData("1.0", "/sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/content", "post", "file")]
    [InlineData("2.0", "/sheetmusic/sets/{identifier}", "post", "file")]
    [InlineData("2.0", "/sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/content", "post", "file")]
    [InlineData("2.0", "/sheetmusic/sets/pdf", "post", "file")]
    [InlineData("2.0", "/sheetmusic/sets/{setId}/parts/pdf", "post", "file")]
    [InlineData("2.0", "/users/{identifier}/profile-picture", "put", "File Size")]
    [InlineData("2.0", "/organizations/{organizationId}/logo", "put", "File")]
    public async Task OpenApiDocument_ShouldRequireMultipartFields(string apiVersion, string path, string method, string required)
    {
        using var document = await GetOpenApiDocumentAsync(apiVersion);

        var body = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method).GetProperty("requestBody");
        var schema = body.GetProperty("content").GetProperty("multipart/form-data").GetProperty("schema");

        body.GetProperty("required").GetBoolean().Should().BeTrue();
        schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Should().BeEquivalentTo(required.Split(' '));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task OpenApiDocument_ShouldRequireTheAliasParameter(string apiVersion)
    {
        using var document = await GetOpenApiDocumentAsync(apiVersion);

        var alias = document.RootElement.GetProperty("paths").GetProperty("/parts/{partIdentifier}/aliases").GetProperty("post")
            .GetProperty("parameters").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "alias");

        alias.GetProperty("required").GetBoolean().Should().BeTrue();
    }

    /// <summary>
    /// Every operation whose success response is not 200. A new operation that returns 201 or 204 must declare it with
    /// <c>[ProducesResponseType]</c> and be listed here.
    /// </summary>
    [Theory]
    [InlineData("1.0", new[]
    {
        "201 post /projects/{projectIdentifier}/sets",
        "204 delete /categories/{categoryIdentifier}",
        "204 delete /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}",
        "204 delete /sheetmusic/sets/{setIdentifier}/categories/{categoryIdentifier}",
        "204 delete /projects/{projectIdentifier}",
        "204 post /parts/index",
        "204 delete /parts/{partIdentifier}"
    })]
    [InlineData("2.0", new[]
    {
        "201 post /users/register",
        "201 post /projects/{projectIdentifier}/sets",
        "201 post /organizations",
        "201 post /organizations/{organizationId}/bands",
        "204 delete /users/{identifier}/profile-picture",
        "204 delete /users/{id}/roles/{roleName}",
        "204 post /users/memberships",
        "204 delete /users/{id}",
        "204 delete /categories/{categoryIdentifier}",
        "204 delete /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}",
        "204 delete /sheetmusic/sets/{setIdentifier}/categories/{categoryIdentifier}",
        "204 post /sheetmusic/sets/{setId}/parts/pdf",
        "204 delete /projects/{projectIdentifier}",
        "204 post /parts/index",
        "204 delete /parts/{partIdentifier}",
        "204 delete /organizations/{organizationId}/bands/{bandId}",
        "204 post /organizations/{organizationId}/admins",
        "204 put /organizations/{organizationId}/admins/{userId}/activate",
        "204 delete /organizations/{organizationId}",
        "204 put /organizations/{organizationId}/deactivate",
        "204 put /organizations/{organizationId}/activate",
        "204 delete /organizations/{organizationId}/logo"
    })]
    public async Task OpenApiDocument_ShouldDocumentTheActualSuccessStatus(string apiVersion, string[] expected)
    {
        using var document = await GetOpenApiDocumentAsync(apiVersion);

        var statuses = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .SelectMany(operation => operation.Value.GetProperty("responses").EnumerateObject()
                    .Where(response => response.Name.StartsWith('2'))
                    .Select(response => $"{response.Name} {operation.Name} {path.Name}")))
            .Where(status => !status.StartsWith("200"));

        statuses.Should().BeEquivalentTo(expected);
    }

    [Theory]
    [InlineData("/users/register", "post", "201", "application/json")]
    [InlineData("/users", "get", "200", "application/json")]
    [InlineData("/users/{identifier}/profile-picture", "get", "200", "image/webp")]
    [InlineData("/organizations/{organizationId}/logo", "get", "200", "image/png image/jpeg image/webp")]
    [InlineData("/organizations/by-slug/{slug}/logo", "get", "200", "image/png image/jpeg image/webp")]
    [InlineData("/organizations", "post", "201", "application/json")]
    [InlineData("/organizations/{organizationId}/bands", "post", "201", "application/json")]
    [InlineData("/sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/pdf", "get", "200", "application/pdf")]
    [InlineData("/sheetmusic/sets/{setIdentifier}/zip", "get", "200", "application/zip")]
    [InlineData("/sheetmusic/sets/{setIdentifier}/zip/token", "get", "200", "text/plain")]
    [InlineData("/sheetmusic/sets/withoutFiles", "get", "200", "application/json")]
    public async Task OpenApiDocument_ShouldDescribeResponseBodies(string path, string method, string status, string contentTypes)
    {
        using var document = await GetOpenApiDocumentAsync("2.0");

        var content = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method)
            .GetProperty("responses").GetProperty(status).GetProperty("content");

        content.EnumerateObject().Select(c => c.Name).Should().BeEquivalentTo(contentTypes.Split(' '));

        foreach (var mediaType in content.EnumerateObject())
            mediaType.Value.TryGetProperty("schema", out _).Should().BeTrue();
    }

    private async Task<JsonDocument> GetOpenApiDocumentAsync(string apiVersion)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        return JsonDocument.Parse(await client.GetStringAsync($"openapi/{apiVersion}.json"));
    }
}
