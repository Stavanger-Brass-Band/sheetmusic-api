using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>
/// The OpenAPI generator only takes responses from metadata such as <c>[ProducesResponseType]</c>; XML
/// <c>&lt;response&gt;</c> comments never reach the document, and an action without metadata is documented as 200 (#593).
/// </summary>
[Collection(Collections.SetList)]
public class OpenApiResponseDocumentationTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly ILookup<string, XElement> ActionComments = XDocument
        .Load(Path.ChangeExtension(typeof(UsersController).Assembly.Location, ".xml"))
        .Descendants("member")
        .ToLookup(member => member.Attribute("name")!.Value);

    private static string XmlTypeName(Type type) => type.IsGenericType
        ? $"{type.GetGenericTypeDefinition().FullName!.Split('`')[0]}{{{string.Join(",", type.GetGenericArguments().Select(XmlTypeName))}}}"
        : type.FullName!.Replace('+', '.');

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task OpenApiDocument_ShouldListExactlyTheResponsesDeclaredOnEachAction(string apiVersion)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        using var document = JsonDocument.Parse(await client.GetStringAsync($"openapi/{apiVersion}.json"));

        var actions = factory.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items
            .SelectMany(group => group.Items)
            .ToList();

        var problems = new List<string>();
        var operationCount = 0;

        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                operationCount++;
                var name = $"{operation.Name.ToUpperInvariant()} {path.Name}";
                var documented = operation.Value.GetProperty("responses").EnumerateObject()
                    .Select(response => int.Parse(response.Name))
                    .ToHashSet();

                var action = actions
                    .Where(description => description.GroupName == GroupName(actions, apiVersion)
                        && $"/{description.RelativePath}" == path.Name
                        && string.Equals(description.HttpMethod, operation.Name, System.StringComparison.OrdinalIgnoreCase))
                    .Select(description => (ControllerActionDescriptor)description.ActionDescriptor)
                    .Single();

                Check(problems, name, action, documented);
            }
        }

        operationCount.Should().BeGreaterThan(0);
        problems.Should().BeEmpty();
    }

    private static string GroupName(IEnumerable<ApiDescription> actions, string apiVersion) =>
        actions.Select(description => description.GroupName!).Distinct().Single(group => group.TrimStart('v') == apiVersion || group.TrimStart('v') + ".0" == apiVersion);

    private static void Check(List<string> problems, string name, ControllerActionDescriptor action, HashSet<int> documented)
    {
        var method = action.MethodInfo;

        var parameters = string.Join(",", method.GetParameters().Select(parameter => XmlTypeName(parameter.ParameterType)));
        var memberName = $"M:{method.DeclaringType!.FullName}.{method.Name}{(parameters.Length == 0 ? "" : $"({parameters})")}";

        var commented = ActionComments[memberName]
            .SelectMany(member => member.Elements("response"))
            .Select(response => int.Parse(response.Attribute("code")!.Value))
            .ToHashSet();

        var declared = method.GetCustomAttributes().OfType<IApiResponseMetadataProvider>().Select(response => response.StatusCode);

        foreach (var code in commented.Union(declared).Except(documented))
            problems.Add($"{name}: {code} is declared on {method.Name} but missing from the document");

        foreach (var code in documented.Except(commented))
            problems.Add($"{name}: {code} is in the document but has no <response> comment on {method.Name}");

        if (documented.Count(code => code is >= 200 and < 300) != 1)
            problems.Add($"{name}: expected exactly one success response");

        var metadata = action.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any())
            return;

        var authorization = metadata.OfType<IAuthorizeData>().ToList();
        if (authorization.Count > 0 && !documented.Contains(401))
            problems.Add($"{name}: requires authentication but does not document 401");

        if (authorization.Any(data => data.Policy is not null || data.Roles is not null) && !documented.Contains(403))
            problems.Add($"{name}: requires a role or policy but does not document 403");
    }
}
