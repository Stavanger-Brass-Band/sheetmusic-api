using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Utility;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>
/// The deployed container apps set ASPNETCORE_FORWARDEDHEADERS_ENABLED=true, so every case runs both with and
/// without it. The ingress appends the real client IP as the rightmost X-Forwarded-For value.
/// </summary>
public class ForwardedHeadersTests
{
    private const string RealClient = "198.51.100.1";

    [Theory]
    [InlineData("token", false)]
    [InlineData("token", true)]
    [InlineData("users/forgot-password", false)]
    [InlineData("users/forgot-password", true)]
    [InlineData("users/reset-password", false)]
    [InlineData("users/reset-password", true)]
    [InlineData("organizations/by-slug/rate-limit-test", false)]
    [InlineData("organizations/by-slug/rate-limit-test", true)]
    public async Task RateLimit_ShouldPartitionOnIngressAppendedAddress(string endpoint, bool forwardedHeadersEnabled)
    {
        using var factory = new SheetMusicWebAppFactory().WithWebHostBuilder(builder =>
        {
            UseForwardedHeadersSetting(builder, forwardedHeadersEnabled);
            builder.UseSetting("RateLimiting:Token:PermitLimit", "2");
            builder.UseSetting("RateLimiting:ForgotPassword:PermitLimit", "2");
            builder.UseSetting("RateLimiting:PublicOrganization:PermitLimit", "2");
            builder.UseSetting("RateLimiting:ResetPassword:PermitLimit", "2");
        });
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        async Task<HttpStatusCode> SendAsync(string forwardedFor)
        {
            using var request = CreateRequest(endpoint);
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        await SendAsync($"203.0.113.1, {RealClient}");
        await SendAsync($"203.0.113.2, {RealClient}");

        (await SendAsync($"203.0.113.3, {RealClient}")).Should().Be(HttpStatusCode.TooManyRequests,
            "a client-supplied address must not give a new quota");
        (await SendAsync("203.0.113.3, 198.51.100.2")).Should().NotBe(HttpStatusCode.TooManyRequests,
            "another real client has its own quota");
    }

    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff:ffff:ffff:ffff", true)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
    [InlineData("198.51.100.1", "198.51.100.2", false)]
    [InlineData("198.51.100.1", "::ffff:198.51.100.1", true)]
    public async Task RegisterRateLimit_ShouldCountAnIPv6ClientByItsSlash64(string first, string second, bool sharedQuota)
    {
        using var factory = new SheetMusicWebAppFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimiting:Register:PermitLimit", "1"));
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        async Task<HttpStatusCode> SendAsync(string forwardedFor)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "users/register") { Content = JsonContent.Create(new { }) };
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        (await SendAsync(first)).Should().NotBe(HttpStatusCode.TooManyRequests);
        (await SendAsync(second) == HttpStatusCode.TooManyRequests).Should().Be(sharedQuota);
        (await SendAsync(first)).Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpsRedirection_ShouldHonorForwardedProto(bool forwardedHeadersEnabled)
    {
        using var factory = new SheetMusicWebAppFactory().WithWebHostBuilder(builder =>
        {
            UseForwardedHeadersSetting(builder, forwardedHeadersEnabled);
            builder.UseSetting("https_port", "443");
        });
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        const string url = "organizations/by-slug/sbb";

        (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.TemporaryRedirect);

        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static void UseForwardedHeadersSetting(IWebHostBuilder builder, bool enabled) =>
        // Configuration key behind the ASPNETCORE_FORWARDEDHEADERS_ENABLED environment variable.
        builder.UseSetting("ForwardedHeaders_Enabled", enabled ? "true" : "false");

    private static HttpRequestMessage CreateRequest(string endpoint) => endpoint switch
    {
        "token" => new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "basic",
                ["username"] = TestUser.Testesen.Email,
                ["password"] = "wrong-password"
            })
        },
        "users/forgot-password" => new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { Email = "rate-limit-test@user.com" })
        },
        "users/reset-password" => new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { Email = "rate-limit-test@user.com", Token = "invalid", NewPassword = "Changed123!" })
        },
        _ => new HttpRequestMessage(HttpMethod.Get, endpoint)
    };
}
