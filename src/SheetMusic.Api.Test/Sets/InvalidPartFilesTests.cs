using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Queries;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Sets;

public class InvalidPartFilesTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private const string Url = "sheetmusic/invalid-part-files";

    [Fact]
    public async Task List_ShouldCoverAllOrganizations_AndReportMissingSeparately()
    {
        var empty = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        var text = await SeedPartAsync(await SeedOrganizationAsync());
        var valid = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        var missing = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        SetupContent(empty, []);
        SetupContent(text, "not a pdf"u8.ToArray());
        SetupContent(valid, TestPdf.Create());
        SetupRead(missing).ThrowsAsync(new NotFoundError("missing"));
        var client = await CreatePlatformAdminClientAsync();

        var invalidIds = new List<Guid>();
        var missingIds = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await client.GetFromJsonAsync<JsonElement>($"{Url}?limit=1{(cursor is null ? "" : $"&after={cursor}")}");
            page.GetProperty("checked").GetInt32().Should().Be(1);
            invalidIds.AddRange(Ids(page, "invalid"));
            missingIds.AddRange(Ids(page, "missing"));
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);

        invalidIds.Should().Contain([empty.Id, text.Id]).And.NotContain([valid.Id, missing.Id]).And.OnlyHaveUniqueItems();
        missingIds.Should().Contain(missing.Id).And.NotContain([empty.Id, text.Id, valid.Id]);
    }

    [Fact]
    public async Task Remove_ShouldDeleteRowAndBlob_SoTheRealFileCanBeUploaded()
    {
        var part = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        SetupContent(part, []);
        var platformAdmin = await CreatePlatformAdminClientAsync();
        var admin = factory.CreateClientWithTestToken(TestUser.Administrator);
        var upload = $"sheetmusic/sets/{part.SetId}/parts/{part.MusicPartId}/content?api-version=2.0";

        (await platformAdmin.DeleteAsync($"{Url}/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        factory.BlobMock.Verify(b => b.DeletePartContentAsync(It.Is<PartRelatedToSet>(i => i.PartId == part.MusicPartId && i.SetId == part.SetId)), Times.Once);
        (await FileUploader.UploadOneFile("part.pdf", TestPdf.Create(), admin, upload)).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remove_ShouldKeepPart_WhenFileIsValidOrMissing(bool isMissing)
    {
        var part = await SeedPartAsync(await SeedOrganizationAsync());
        if (isMissing)
            SetupRead(part).ThrowsAsync(new NotFoundError("missing"));
        else
            SetupContent(part, TestPdf.Create());
        var client = await CreatePlatformAdminClientAsync();

        (await client.DeleteAsync($"{Url}/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        await AssertKeptAsync(part);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreadablePdf_ShouldBeListedAsUnreadable_AndNotRemovable(bool isPasswordProtected)
    {
        var part = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        SetupContent(part, isPasswordProtected
            ? TestPdf.Create(userPassword: "secret")
            : [.. "junk line\n"u8, .. TestPdf.Create()]);
        var client = await CreatePlatformAdminClientAsync();

        var page = await client.GetFromJsonAsync<JsonElement>($"{Url}?limit=200");

        Ids(page, "unreadable").Should().Contain(part.Id);
        Ids(page, "invalid").Should().NotContain(part.Id);
        (await client.DeleteAsync($"{Url}/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        await AssertKeptAsync(part);
    }

    [Theory]
    [InlineData("valid", HttpStatusCode.Conflict)]
    [InlineData("unreadable", HttpStatusCode.Conflict)]
    [InlineData("failing", HttpStatusCode.FailedDependency)]
    public async Task Remove_ShouldKeepPart_WhenLegacyCopyMayBeAPdf(string legacy, HttpStatusCode expected)
    {
        var part = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        SetupContent(part, []);
        var legacyRead = factory.BlobMock.Setup(b => b.GetMusicPartContentStreamAsync(
            It.Is<PartRelatedToSet>(i => i.PartId == part.MusicPartId && i.OrganizationId == null), It.IsAny<CancellationToken>()));
        if (legacy == "failing")
            legacyRead.ThrowsAsync(new BlobInteractionError("storage is down", new IOException()));
        else
            legacyRead.ReturnsAsync(() => new MemoryStream(TestPdf.Create(userPassword: legacy == "unreadable" ? "secret" : null)));
        var client = await CreatePlatformAdminClientAsync();

        (await client.DeleteAsync($"{Url}/{part.Id}")).StatusCode.Should().Be(expected);

        await AssertKeptAsync(part);
        SetupContent(part, TestPdf.Create());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public async Task List_ShouldReturn400_ForLimitOutOfRange(int limit)
    {
        var client = await CreatePlatformAdminClientAsync();

        var response = await client.GetAsync($"{Url}?limit={limit}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("limit", out _).Should().BeTrue();
    }

    [Fact]
    public async Task List_ShouldPropagateCancellation_WhenStorageFailsBecauseOfIt()
    {
        var part = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        _ = factory.Server;
        using var cancellation = new CancellationTokenSource();
        var blobClient = new Mock<IBlobClient>();
        blobClient.Setup(b => b.GetMusicPartContentStreamAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
            .Callback(cancellation.Cancel)
            .ThrowsAsync(new BlobInteractionError("aborted", new IOException()));
        using var scope = factory.Services.CreateScope();
        var handler = new GetInvalidPartFiles.Handler(blobClient.Object, scope.ServiceProvider.GetRequiredService<SheetMusicContext>(),
            scope.ServiceProvider.GetRequiredService<AuditLog>(), NullLogger<GetInvalidPartFiles.Handler>.Instance);

        var act = () => handler.Handle(new GetInvalidPartFiles(null, 200), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await AssertKeptAsync(part);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StorageFailure_ShouldBeListedAsFailed_AndReturn424OnDelete(bool failsWhileReading)
    {
        var part = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        var error = new BlobInteractionError("storage is down", new IOException());
        if (failsWhileReading)
        {
            var stream = new Mock<MemoryStream> { CallBase = true };
            stream.Setup(s => s.CopyToAsync(It.IsAny<Stream>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ThrowsAsync(error);
            SetupRead(part).ReturnsAsync(stream.Object);
        }
        else
            SetupRead(part).ThrowsAsync(error);
        var client = await CreatePlatformAdminClientAsync();

        (await client.DeleteAsync($"{Url}/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.FailedDependency);
        var page = await client.GetFromJsonAsync<JsonElement>($"{Url}?limit=200");
        Ids(page, "failed").Should().Equal(part.Id);
        Ids(page, "invalid").Should().NotContain(part.Id);

        await AssertKeptAsync(part);
        // Leave the shared mock readable for the tests that list every part.
        SetupContent(part, TestPdf.Create());
    }

    [Fact]
    public async Task Endpoints_ShouldReturn403_ForOrganizationAdmin()
    {
        var part = await SeedPartAsync(TenantSeed.StavangerBrassBandOrganizationId);
        SetupContent(part, []);
        var admin = factory.CreateClientWithTestToken(TestUser.Administrator);
        admin.DefaultRequestHeaders.Add("x-api-version", "2.0");

        (await admin.GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.DeleteAsync($"{Url}/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await AssertKeptAsync(part);
    }

    private static IEnumerable<Guid> Ids(JsonElement page, string list) =>
        page.GetProperty(list).EnumerateArray().Select(item => item.GetProperty("id").GetGuid());

    private Moq.Language.Flow.ISetup<Api.BlobStorage.IBlobClient, Task<Stream>> SetupRead(SheetMusicPart part) =>
        factory.BlobMock.Setup(b => b.GetMusicPartContentStreamAsync(It.Is<PartRelatedToSet>(i => i.PartId == part.MusicPartId), It.IsAny<CancellationToken>()));

    private void SetupContent(SheetMusicPart part, byte[] content)
    {
        _ = factory.Server;
        SetupRead(part).ReturnsAsync(() => new MemoryStream(content));
    }

    private async Task<Guid> SeedOrganizationAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Other", ShortName = "O", Slug = $"other-{Guid.NewGuid():N}" };
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();
        return organization.Id;
    }

    private async Task<SheetMusicPart> SeedPartAsync(Guid organizationId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var partOnSet = new SheetMusicPart
        {
            Id = Guid.NewGuid(),
            Set = new SheetMusicSet(Random.Shared.Next(10_000, int.MaxValue), $"Set {Guid.NewGuid():N}") { OrganizationId = organizationId },
            Part = new MusicPart { Id = Guid.NewGuid(), Name = $"Part {Guid.NewGuid():N}", OrganizationId = organizationId }
        };
        db.SheetMusicParts.Add(partOnSet);
        await db.SaveChangesAsync();
        return partOnSet;
    }

    private async Task AssertKeptAsync(SheetMusicPart part)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.SheetMusicParts.IgnoreQueryFilters().AnyAsync(p => p.Id == part.Id)).Should().BeTrue();
        factory.BlobMock.Verify(b => b.DeletePartContentAsync(It.Is<PartRelatedToSet>(i => i.PartId == part.MusicPartId)), Times.Never);
    }

    private async Task<HttpClient> CreatePlatformAdminClientAsync()
    {
        var testUser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Platform admin",
            Email = $"platform-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var appUser = testUser.AsApplicationUser();
        (await userManager.CreateAsync(appUser, testUser.Password)).Succeeded.Should().BeTrue();
        (await userManager.AddToRoleAsync(appUser, Roles.PlatformAdmin)).Succeeded.Should().BeTrue();

        var client = factory.CreateClientWithTestToken(testUser);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }
}
