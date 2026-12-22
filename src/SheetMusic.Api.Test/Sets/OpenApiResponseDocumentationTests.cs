using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace SheetMusic.Api.Test.Sets;

/// <summary>
/// The generated document only contains the responses an action declares through metadata; an XML
/// <c>&lt;response&gt;</c> comment alone adds nothing. These tests hold every action's declarations against the document.
/// </summary>
[Collection(Collections.SetList)]
public partial class OpenApiResponseDocumentationTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    /// <summary>Every other operation succeeds with 200. Add new 201 and 204 actions here.</summary>
    private static readonly Dictionary<string, int> NonOkSuccessCodes = new()
    {
        ["POST /organizations"] = 201,
        ["POST /organizations/{organizationId}/bands"] = 201,
        ["POST /users/register"] = 201,
        ["POST /projects/{projectIdentifier}/sets"] = 201,
        ["POST /organizations/{organizationId}/admins"] = 204,
        ["PUT /organizations/{organizationId}/admins/{userId}/activate"] = 204,
        ["DELETE /organizations/{organizationId}"] = 204,
        ["PUT /organizations/{organizationId}/deactivate"] = 204,
        ["PUT /organizations/{organizationId}/activate"] = 204,
        ["DELETE /organizations/{organizationId}/logo"] = 204,
        ["DELETE /organizations/{organizationId}/bands/{bandId}"] = 204,
        ["DELETE /users/{id}"] = 204,
        ["DELETE /users/{id}/roles/{roleName}"] = 204,
        ["DELETE /users/{identifier}/profile-picture"] = 204,
        ["POST /users/memberships"] = 204,
        ["POST /parts/index"] = 204,
        ["DELETE /parts/{partIdentifier}"] = 204,
        ["DELETE /projects/{projectIdentifier}"] = 204,
        ["DELETE /categories/{categoryIdentifier}"] = 204,
        ["DELETE /sheetmusic/sets/{setIdentifier}/categories/{categoryIdentifier}"] = 204,
        ["DELETE /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}"] = 204,
        ["POST /sheetmusic/sets/{setId}/parts/pdf"] = 204,
        ["DELETE /sheetmusic/invalid-part-files/{id}"] = 204,
    };

    /// <summary>Anonymous operations that cannot fail.</summary>
    private static readonly string[] OperationsWithoutErrors = ["GET /users/password-requirements"];

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task OpenApiDocument_ShouldDocumentEveryResponseDeclaredOnEachAction(string apiVersion)
    {
        var operations = await ReadOperationsAsync(apiVersion);
        var xmlResponses = ReadXmlResponseCodes();

        var actions = factory.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items
            .Where(group => group.GroupName == apiVersion)
            .SelectMany(group => group.Items)
            .ToDictionary(description => $"{description.HttpMethod} /{RouteConstraint().Replace(description.RelativePath!, "{$1}")}");

        operations.Keys.Should().BeEquivalentTo(actions.Keys);

        var problems = new List<string>();

        foreach (var (key, description) in actions)
        {
            var method = ((ControllerActionDescriptor)description.ActionDescriptor).MethodInfo;
            var metadata = description.ActionDescriptor.EndpointMetadata;
            var documented = operations[key];

            var attributes = method.GetCustomAttributes<ProducesResponseTypeAttribute>().Select(a => a.StatusCode).ToList();
            var producesType = method.GetCustomAttributes<ProducesAttribute>().Any(a => a.Type is not null);
            var comments = xmlResponses.GetValueOrDefault($"{method.DeclaringType!.FullName}.{method.Name}") ?? [];

            var declared = attributes.Concat(comments).ToHashSet();
            if (producesType)
                declared.Add(200);

            var expectedSuccess = NonOkSuccessCodes.GetValueOrDefault(key, 200);
            var documentedSuccess = documented.Keys.Where(code => code is >= 200 and < 300).ToList();

            if (!declared.Contains(expectedSuccess))
                problems.Add($"{key}: success code {expectedSuccess} is not declared on the action");

            if (documentedSuccess is not [var success] || success != expectedSuccess)
                problems.Add($"{key}: documents success [{string.Join(", ", documentedSuccess)}], expected {expectedSuccess}");

            problems.AddRange(declared.Except(documented.Keys).Select(code => $"{key}: declared {code} is missing from the document"));

            if (!declared.Any(code => code >= 400) && !OperationsWithoutErrors.Contains(key))
                problems.Add($"{key}: no error response is declared on the action");

            var authorization = metadata.OfType<IAllowAnonymous>().Any() ? [] : metadata.OfType<IAuthorizeData>().ToList();

            if (authorization.Count > 0 && !documented.ContainsKey(401))
                problems.Add($"{key}: requires authentication but does not document 401");

            if (authorization.Any(a => a.Policy is not null || a.Roles is not null) && !documented.ContainsKey(403))
                problems.Add($"{key}: requires a policy or role but does not document 403");

            if (metadata.OfType<EnableRateLimitingAttribute>().Any() && !documented.ContainsKey(429))
                problems.Add($"{key}: is rate limited but does not document 429");
        }

        problems.Should().BeEmpty();
    }

    /// <summary>
    /// Failures thrown below the action, which the declaration check above cannot discover. Version 2.0 only operations
    /// are skipped for 1.0.
    /// </summary>
    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task OpenApiDocument_ShouldDocumentBlobStorageFailures(string apiVersion)
    {
        var operations = await ReadOperationsAsync(apiVersion);
        string[] allVersions =
        [
            "POST /sheetmusic/sets/{identifier}",
            "POST /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/content",
            "GET /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/pdf",
            "GET /sheetmusic/sets/{setIdentifier}/zip",
            "GET /sheetmusic/sets/withoutFiles",
        ];
        string[] version2Only =
        [
            "PUT /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}",
            "POST /sheetmusic/sets/pdf",
            "POST /sheetmusic/sets/{setId}/parts/pdf",
            "PUT /users/{identifier}/profile-picture",
            "GET /users/{identifier}/profile-picture",
            "PUT /organizations/{organizationId}/logo",
            "GET /organizations/{organizationId}/logo",
            "GET /organizations/by-slug/{slug}/logo",
            "DELETE /sheetmusic/invalid-part-files/{id}",
        ];

        foreach (var key in apiVersion == "2.0" ? [.. allVersions, .. version2Only] : allVersions)
        {
            operations[key].Should().ContainKey(424, key);
            MediaTypes(operations[key][424]).Should().Contain("application/json", key);
        }
    }

    [Theory]
    [InlineData("POST /sheetmusic/sets/pdf")]
    [InlineData("POST /sheetmusic/sets/{setId}/parts/pdf")]
    [InlineData("POST /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/content")]
    public async Task OpenApiDocument_ShouldDocumentProblemDetailsAsTheBadRequestBodyOfPdfUploads(string key)
    {
        var operations = await ReadOperationsAsync("2.0");

        var response = operations[key][400];
        MediaTypes(response).Should().Equal("application/json");
        response.GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()
            .Should().Be("#/components/schemas/ProblemDetails");
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task OpenApiDocument_ShouldDeclareDownloadErrorsWithTheirActualMediaTypes(string apiVersion)
    {
        var operations = await ReadOperationsAsync(apiVersion);
        var zip = operations["GET /sheetmusic/sets/{setIdentifier}/zip"];
        var pdf = operations["GET /sheetmusic/sets/{setIdentifier}/parts/{partIdentifier}/pdf"];

        MediaTypes(zip[400]).Should().Equal("application/problem+json");
        MediaTypes(zip[404]).Should().BeEquivalentTo(["application/problem+json", "application/json"]);
        MediaTypes(pdf[400]).Should().Equal("application/problem+json");
        MediaTypes(pdf[404]).Should().BeEquivalentTo(["application/problem+json", "application/json"]);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task OpenApiDocument_ShouldNotRepeatErrorBodiesUnderExtraMediaTypes(string apiVersion)
    {
        var operations = await ReadOperationsAsync(apiVersion);

        var problems =
            from operation in operations
            from response in operation.Value
            where response.Key >= 400 && response.Value.TryGetProperty("content", out _)
            from media in response.Value.GetProperty("content").EnumerateObject()
            where media.Name == "text/json"
                || media.Name == "text/plain" && media.Value.GetProperty("schema").TryGetProperty("$ref", out _)
            select $"{operation.Key} {response.Key}: {media.Name}";

        problems.Should().BeEmpty();
    }

    private async Task<Dictionary<string, Dictionary<int, JsonElement>>> ReadOperationsAsync(string apiVersion)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        using var document = JsonDocument.Parse(await client.GetStringAsync($"openapi/{apiVersion}.json"));

        return document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(operation => (
                Key: $"{operation.Name.ToUpperInvariant()} {path.Name}",
                Responses: operation.Value.GetProperty("responses").EnumerateObject().ToDictionary(r => int.Parse(r.Name), r => r.Value.Clone()))))
            .ToDictionary(operation => operation.Key, operation => operation.Responses);
    }

    private static IEnumerable<string> MediaTypes(JsonElement response) =>
        response.TryGetProperty("content", out var content) ? content.EnumerateObject().Select(media => media.Name) : [];

    /// <summary>Response codes from the XML comments, keyed by "Namespace.Controller.Action".</summary>
    private static Dictionary<string, List<int>> ReadXmlResponseCodes() =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, $"{typeof(Program).Assembly.GetName().Name}.xml"))
            .Descendants("member")
            .Where(member => member.Attribute("name")!.Value.StartsWith("M:") && member.Elements("response").Any())
            .GroupBy(member => member.Attribute("name")!.Value[2..].Split('(')[0])
            .ToDictionary(
                group => group.Key,
                group => group.Elements("response").Select(r => int.Parse(r.Attribute("code")!.Value)).Distinct().ToList());

    [GeneratedRegex(@"\{\*{0,2}(\w+)[^}]*\}")]
    private static partial Regex RouteConstraint();
}
