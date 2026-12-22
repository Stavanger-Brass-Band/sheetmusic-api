using FluentAssertions;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Sets;

/// <summary>
/// <c>X-Band-Id</c> must be documented on the operations it has an effect on, and only those (#594). Add new actions
/// using <see cref="ActiveBandScope"/> here.
/// </summary>
[Collection(Collections.SetList)]
public class ActiveBandHeaderOpenApiTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly string[] SharedOperations =
    [
        "GET /sheetmusic/sets",
        "GET /sheetmusic/sets/withoutFiles",
        "POST /sheetmusic/sets",
        "GET /parts",
        "POST /parts",
        "POST /parts/index",
        "GET /categories",
        "POST /categories",
        "GET /projects",
        "POST /projects"
    ];

    private static readonly string[] Version2Operations =
    [
        "POST /sheetmusic/sets/pdf",
        "GET /musicians",
        "GET /users",
        "PUT /users/{id}/parts"
    ];

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task OpenApiDocument_ShouldDocumentBandHeaderOnlyWhereItHasAnEffect(string apiVersion)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        using var document = JsonDocument.Parse(await client.GetStringAsync($"openapi/{apiVersion}.json"));

        var headers = new Dictionary<string, JsonElement>();

        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                if (!operation.Value.TryGetProperty("parameters", out var parameters))
                    continue;

                foreach (var parameter in parameters.EnumerateArray().Where(p => p.GetProperty("name").GetString() == ActiveBandScope.HeaderName))
                    headers.Add($"{operation.Name.ToUpperInvariant()} {path.Name}", parameter);
            }
        }

        headers.Keys.Should().BeEquivalentTo(apiVersion == "1.0" ? SharedOperations : [.. SharedOperations, .. Version2Operations]);

        foreach (var header in headers.Values)
        {
            header.GetProperty("in").GetString().Should().Be("header");
            (header.TryGetProperty("required", out var required) && required.GetBoolean()).Should().BeFalse();
            header.GetProperty("schema").GetProperty("format").GetString().Should().Be("uuid");
        }
    }
}
