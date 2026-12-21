using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users.Authorization;
using System;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Users;

/// <summary>
/// Runs real requests through the JWT bearer pipeline and inspects the <see cref="ITenantContext"/> resolved
/// from the request scope once the request has completed.
/// </summary>
public class TenantContextPipelineTests
{
    private const string TestSigningKey = "sheetmusic-api-test-signing-key-not-used-in-production";

    [Fact]
    public async Task AuthenticatedRequest_ShouldPopulateTenantContext()
    {
        var capture = new TenantContextCapture();
        using var factory = CreateFactory(capture);
        await SeedStavangerBrassBandAsync(factory);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken(TestUser.Musikant.Identifier));
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var response = await client.GetAsync("sheetmusic/sets");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var tenant = capture.TenantContext!;
        tenant.UserId.Should().Be(TestUser.Musikant.Identifier);
        tenant.IsAuthenticated.Should().BeTrue();
        tenant.OrganizationIds.Should().BeEquivalentTo([TenantSeed.StavangerBrassBandOrganizationId]);
        tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId]);
        tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Musikant).Should().BeTrue();
    }

    [Fact]
    public async Task AnonymousRequest_ShouldGetEmptyTenantContext()
    {
        var capture = new TenantContextCapture();
        using var factory = CreateFactory(capture);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var response = await client.GetAsync("sheetmusic/sets");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var tenant = capture.TenantContext!;
        tenant.UserId.Should().BeNull();
        tenant.IsAuthenticated.Should().BeFalse();
        tenant.Memberships.Should().BeEmpty();
        tenant.OrganizationIds.Should().BeEmpty();
        tenant.BandIds.Should().BeEmpty();
    }

    /// <summary>
    /// Uses the real JWT bearer handler (see <see cref="JwtRoleClaimTests"/>) and wraps the pipeline in a
    /// middleware that captures the request-scoped <see cref="ITenantContext"/>.
    /// </summary>
    private static WebApplicationFactory<Program> CreateFactory(TenantContextCapture capture) =>
        new SheetMusicWebAppFactory().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.PostConfigureAll<JwtBearerOptions>(o => o.ForwardAuthenticate = null);
                services.AddSingleton<IStartupFilter>(new CaptureTenantContextStartupFilter(capture));
            }));

    /// <summary>
    /// The in-memory database doesn't run the migration that seeds the SBB organization and bands, and
    /// <see cref="AuthResolver"/> only lets users reach existing, active tenants.
    /// </summary>
    private static async Task SeedStavangerBrassBandAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Organizations.Add(new Organization
        {
            Id = TenantSeed.StavangerBrassBandOrganizationId,
            Name = "Stavanger Brass Band",
            ShortName = "SBB",
            Slug = "sbb",
            Bands =
            [
                new Band { Id = TenantSeed.SbbBandId, Name = "Stavanger Brass Band", ShortName = "SBB" },
                new Band { Id = TenantSeed.SbbUngBandId, Name = "SBB Ung", ShortName = "SBB Ung", SortOrder = 1 }
            ]
        });
        await db.SaveChangesAsync();
    }

    private static string CreateToken(Guid userId)
    {
        var handler = new JwtSecurityTokenHandler();
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(ClaimTypes.Name, userId.ToString())]),
            Expires = DateTime.UtcNow.AddMinutes(15),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.ASCII.GetBytes(TestSigningKey)), SecurityAlgorithms.HmacSha256Signature)
        };

        return handler.WriteToken(handler.CreateToken(descriptor));
    }

    private sealed class TenantContextCapture
    {
        public ITenantContext? TenantContext { get; set; }
    }

    private sealed class CaptureTenantContextStartupFilter(TenantContextCapture capture) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                // Same scoped instance AuthResolver fills later in the pipeline; captured up front so the
                // test never races the middleware finishing after the response has been sent.
                capture.TenantContext = context.RequestServices.GetRequiredService<ITenantContext>();
                await nextMiddleware();
            });
            next(app);
        };
    }
}
