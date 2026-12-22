using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Email;
using SheetMusic.Api.Search;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;

namespace SheetMusic.Api.Test.Infrastructure;

public class SheetMusicWebAppFactory : WebApplicationFactory<Program>
{
    public ServiceProvider TestServices = null!;
    public Mock<IBlobClient> BlobMock = null!;
    public Mock<IPdfPageHeaderRecognizer> PageHeaderRecognizerMock = null!;
    public Mock<IPdfPartNameExtractor> PartNameExtractorMock = null!;
    public Mock<IPdfSetMetadataExtractor> SetMetadataExtractorMock = null!;
    public FakeIndexAdminService FakeIndexAdmin = null!;
    public FakeEmailSender FakeEmail = null!;
    public Mock<IChatClient> ChatClientMock = null!;
    /// <summary>Extra EF interceptors for the test host's context; add them before creating the first client.</summary>
    public List<IInterceptor> DbInterceptors { get; } = [];
    private readonly Guid sessionId;

    public SheetMusicWebAppFactory()
    {
        sessionId = Guid.NewGuid();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("SkipMigrations", "true");

        // Jwt:SigningKey has no committed fallback (issue #237) - startup fails fast without it, so
        // every test host needs its own value. Only ever used to sign tokens within this test process.
        builder.UseSetting("Jwt:SigningKey", "sheetmusic-api-test-signing-key-not-used-in-production");
        builder.UseSetting("Agent:SharedSecret", "sheetmusic-api-test-agent-secret");

        // appsettings.Development.json points ConnectionStrings:blobs at the local Azurite emulator, but
        // no emulator is running for this in-memory test host. Program.cs resolves a real BlobServiceClient
        // from that connection string to back Data Protection's key ring (issue #235); left unset, that
        // resolution fails fast with InvalidOperationException and Program.cs falls back to its default,
        // filesystem-based key storage - exactly what this process-local test host needs. IBlobClient
        // itself is separately replaced with BlobMock below, so this override doesn't affect blob-content tests.
        builder.UseSetting("ConnectionStrings:blobs", "");

        // This factory instance is shared across all tests in a collection, so the rate limiter
        // partition (keyed by client IP) accumulates requests across every test method. Use a
        // generous limit here so unrelated tests don't trip 429s; tests that specifically verify
        // rate limiting behaviour spin up their own isolated factory with a low limit instead.
        builder.UseSetting("RateLimiting:Token:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:Token:WindowSeconds", "60");
        builder.UseSetting("RateLimiting:ForgotPassword:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:ForgotPassword:WindowSeconds", "60");
        builder.UseSetting("RateLimiting:ResetPassword:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:ResetPassword:WindowSeconds", "60");
        builder.UseSetting("RateLimiting:PublicOrganization:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:PublicOrganization:WindowSeconds", "60");
        builder.UseSetting("RateLimiting:Register:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:Register:WindowSeconds", "60");

        // Likewise, the audit throttle's counts are shared by every test using this instance. Tests of the throttling
        // itself set low limits on their own factory.
        builder.UseSetting("AuditLog:Aggregation:IndividualEventsPerKeyPerHour", "1000");
        builder.UseSetting("AuditLog:Aggregation:DailyBudget", "100000");

        builder.ConfigureTestServices(services =>
        {
            BlobMock = new Mock<IBlobClient>();
            BlobMock.Setup(b => b.GetMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<byte>());
            BlobMock.Setup(b => b.GetMusicPartContentStreamAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new MemoryStream());
            BlobMock.Setup(b => b.HasPdfFileAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            services.TryRemoveService<IBlobClient>();
            services.AddSingleton(BlobMock.Object);

            FakeIndexAdmin = new FakeIndexAdminService();
            services.TryRemoveService<IIndexAdminService>();
            services.AddSingleton<IIndexAdminService>(FakeIndexAdmin);

            FakeEmail = new FakeEmailSender();
            services.TryRemoveService<IEmailSender>();
            services.AddSingleton<IEmailSender>(FakeEmail);

            services.TryRemoveService<IChatClient>();
            ChatClientMock = new Mock<IChatClient>();
            ChatClientMock.Setup(client => client.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Test agent answer")));
            services.AddSingleton(ChatClientMock.Object);

            PageHeaderRecognizerMock = new Mock<IPdfPageHeaderRecognizer>();
            PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            services.TryRemoveService<IPdfPageHeaderRecognizer>();
            services.AddSingleton(PageHeaderRecognizerMock.Object);

            PartNameExtractorMock = new Mock<IPdfPartNameExtractor>();
            PartNameExtractorMock.Setup(extractor => extractor.ExtractPartNamesAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyList<string> headerTexts, CancellationToken _) => headerTexts.Select(headerText => (string?)headerText).ToList());
            services.TryRemoveService<IPdfPartNameExtractor>();
            services.AddSingleton(PartNameExtractorMock.Object);

            SetMetadataExtractorMock = new Mock<IPdfSetMetadataExtractor>();
            SetMetadataExtractorMock.Setup(extractor => extractor.ExtractAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PdfSetMetadata("Test PDF Set", "Test Composer", "Test Arranger"));
            services.TryRemoveService<IPdfSetMetadataExtractor>();
            services.AddSingleton(SetMetadataExtractorMock.Object);

            // Remove Resend services to avoid requiring an API key in tests
            var resendDescriptors = services.Where(d =>
                d.ServiceType.FullName != null &&
                d.ServiceType.FullName.StartsWith("Resend")).ToList();
            foreach (var descriptor in resendDescriptors)
                services.Remove(descriptor);

            var authBuilder = services.AddAuthentication();
            authBuilder.AddScheme<IntgTestSchemeOptions, IntgTestAuthenticationHandler>(IntgTestAuthenticationHandler.AuthenticationScheme, opts => { });
            services.PostConfigureAll<JwtBearerOptions>(o => o.ForwardAuthenticate = IntgTestAuthenticationHandler.AuthenticationScheme);

            // Remove all EF Core and DbContext-related services
            var efDescriptors = services.Where(d => 
                d.ServiceType.Namespace != null && 
                (d.ServiceType.Namespace.StartsWith("Microsoft.EntityFrameworkCore") ||
                 d.ServiceType == typeof(SheetMusicContext) ||
                 d.ServiceType == typeof(DbContextOptions<SheetMusicContext>) ||
                 d.ServiceType == typeof(DbContextOptions))).ToList();
            
            foreach (var descriptor in efDescriptors)
            {
                services.Remove(descriptor);
            }
            
            // Add InMemory DbContext with fresh services
            services.AddDbContext<SheetMusicContext>(options => options
                .UseInMemoryDatabase($"SheetMusicIntegrationTest_{sessionId}")
                .AddInterceptors([new LegacyTenantDefaultsInterceptor(), .. DbInterceptors]));

            // Requests use the tenant AuthResolver loads for the caller. Tests that read or seed through
            // Services.CreateScope() have no request and no tenant, so the tenant query filters (#498) would hide
            // every row; give those direct-database scopes the SBB tenant all single-organization tests use.
            services.TryRemoveService<SheetMusicContext>();
            services.AddScoped(provider => new SheetMusicContext(
                provider.GetRequiredService<DbContextOptions<SheetMusicContext>>(),
                provider.GetRequiredService<IHttpContextAccessor>().HttpContext is null
                    ? TestTenant.For(TenantSeed.StavangerBrassBandOrganizationId)
                    : provider.GetRequiredService<ITenantContext>()));

            var sp = services.BuildServiceProvider();
            TestServices = sp;

            SeedUserData();
        });

        base.ConfigureWebHost(builder);
    }

    private void SeedUserData()
    {
        using var scope = TestServices.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();

        roleManager.CreateAsync(new IdentityRole<Guid> { Name = Roles.Admin }).GetAwaiter().GetResult();
        roleManager.CreateAsync(new IdentityRole<Guid> { Name = Roles.Noteansvarlig }).GetAwaiter().GetResult();
        roleManager.CreateAsync(new IdentityRole<Guid> { Name = Roles.Musikant }).GetAwaiter().GetResult();
        roleManager.CreateAsync(new IdentityRole<Guid> { Name = Roles.Arkivleser }).GetAwaiter().GetResult();
        roleManager.CreateAsync(new IdentityRole<Guid> { Name = Roles.Prosjektleder }).GetAwaiter().GetResult();
        roleManager.CreateAsync(new IdentityRole<Guid> { Name = Roles.PlatformAdmin }).GetAwaiter().GetResult();

        SeedStavangerBrassBand(db);

        SeedUser(userManager, db, TestUser.Testesen, Roles.Musikant);
        var testesen = userManager.FindByIdAsync(TestUser.Testesen.Identifier.ToString()).GetAwaiter().GetResult();
        userManager.AddToRoleAsync(testesen!, Roles.Arkivleser).GetAwaiter().GetResult();
        SeedUser(userManager, db, TestUser.Musikant, Roles.Musikant);
        SeedUser(userManager, db, TestUser.Noteansvarlig, Roles.Noteansvarlig);
        SeedUser(userManager, db, TestUser.Arkivleser, Roles.Arkivleser);
        SeedUser(userManager, db, TestUser.Administrator, Roles.Admin);
        SeedUser(userManager, db, TestUser.Prosjektleder, Roles.Prosjektleder);

        // The in-memory database doesn't run the migration that seeds the SBB organization and bands, and
        // AuthResolver only lets users reach existing, active tenants.
        if (!db.Organizations.Any(o => o.Id == TenantSeed.StavangerBrassBandOrganizationId))
        {
            db.Organizations.Add(new Organization
            {
                Id = TenantSeed.StavangerBrassBandOrganizationId,
                Name = "Stavanger Brass Band",
                ShortName = "SBB",
                Slug = "sbb",
                Bands =
                [
                    new Band { Id = TenantSeed.SbbBandId, Name = "Stavanger Brass Band", ShortName = "SBB", AllowSelfRegistration = true },
                    new Band { Id = TenantSeed.SbbUngBandId, Name = "SBB Ung", ShortName = "SBB Ung", SortOrder = 1, AllowSelfRegistration = true }
                ]
            });
        }

        db.SaveChanges();
    }

    /// <summary>
    /// The in-memory database doesn't run the <c>AddOrganizationBandMembership</c> migration, so mirror its
    /// seeded SBB organization and bands here; <see cref="Musician.BandId"/> is required and must reference one.
    /// </summary>
    private static void SeedStavangerBrassBand(SheetMusicContext db)
    {
        db.Organizations.Add(new Organization
        {
            Id = TenantSeed.StavangerBrassBandOrganizationId,
            Name = "Stavanger Brass Band",
            ShortName = "SBB",
            Slug = "sbb",
            Bands =
            [
                new Band { Id = TenantSeed.SbbBandId, Name = "SBB", ShortName = "SBB", SortOrder = 1, AllowSelfRegistration = true },
                new Band { Id = TenantSeed.SbbUngBandId, Name = "SBB Ung", ShortName = "SBB Ung", SortOrder = 2, AllowSelfRegistration = true }
            ]
        });
    }

    private static void SeedUser(UserManager<ApplicationUser> userManager, SheetMusicContext db, TestUser testUser, string role)
    {
        var appUser = testUser.AsApplicationUser();
        userManager.CreateAsync(appUser, testUser.Password).GetAwaiter().GetResult();
        userManager.AddToRoleAsync(appUser, role).GetAwaiter().GetResult();

        db.Musicians.Add(new Musician
        {
            Id = testUser.Identifier,
            Name = testUser.Name,
            BandId = TenantSeed.SbbBandId,
            ApplicationUserId = appUser.Id
        });
    }

    public HttpClient CreateClientWithTestToken(TestUser user)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(user));

        return client;
    }
}
