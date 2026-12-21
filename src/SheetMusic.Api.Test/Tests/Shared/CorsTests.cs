using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Moq;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Tests.Shared;

/// <summary>
/// UseCors must run before UseAuthentication/UseAuthorization (see Program.cs) so that CORS headers are
/// present even on 401/403 responses - otherwise the browser reports a CORS error instead of surfacing
/// the real auth failure to the frontend. Allowed origins come from <c>Cors:AllowedOrigins</c> (issue #512).
/// </summary>
[Collection(Collections.Set)]
public class CorsTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    [Fact]
    public async Task GetCategoryList_ShouldIncludeCorsHeader_WhenUnauthenticatedFromTestFrontend()
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "categories");
        request.Headers.Add("Origin", "https://noter-test.stavanger-brassband.no");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.Should().ContainSingle(h => h.Key == "Access-Control-Allow-Origin")
            .Which.Value.Should().ContainSingle("https://noter-test.stavanger-brassband.no");
    }

    [Fact]
    public async Task GetCategoryList_ShouldNotIncludeCorsHeader_WhenOriginNotAllowed()
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "categories");
        request.Headers.Add("Origin", "https://not-allowed.example.com");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.Should().NotContain(h => h.Key == "Access-Control-Allow-Origin");
    }

    [Fact]
    public async Task GetCategoryList_ShouldIncludeCorsHeader_WhenOriginComesFromConfiguration()
    {
        const string configuredOrigin = "https://configured-frontend.example.com";
        using var isolatedFactory = new SheetMusicWebAppFactory();
        using var configuredFactory = isolatedFactory.WithWebHostBuilder(builder =>
            builder.UseSetting($"{ConfigKeys.CorsAllowedOrigins}:0", configuredOrigin));
        var client = configuredFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "categories");
        request.Headers.Add("Origin", configuredOrigin);

        var response = await client.SendAsync(request);

        response.Headers.Should().ContainSingle(h => h.Key == "Access-Control-Allow-Origin")
            .Which.Value.Should().ContainSingle(configuredOrigin);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void GetCorsAllowedOrigins_ShouldThrow_WhenListIsEmptyOutsideDevelopment(string environmentName)
    {
        var configuration = BuildConfiguration(new Dictionary<string, string?> { [$"{ConfigKeys.CorsAllowedOrigins}:0"] = " " });

        Action act = () => IServiceCollectionExtensions.GetCorsAllowedOrigins(configuration, Environment(environmentName));

        act.Should().Throw<MissingConfigurationException>().WithMessage($"*{ConfigKeys.CorsAllowedOrigins}*");
    }

    [Fact]
    public void GetCorsAllowedOrigins_ShouldAllowEmptyList_InDevelopment()
    {
        var configuration = BuildConfiguration([]);

        var origins = IServiceCollectionExtensions.GetCorsAllowedOrigins(configuration, Environment(Environments.Development));

        origins.Should().BeEmpty();
    }

    private static IConfiguration BuildConfiguration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static IHostEnvironment Environment(string name) =>
        Mock.Of<IHostEnvironment>(env => env.EnvironmentName == name);
}
