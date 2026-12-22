using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts.ViewModels;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Utility;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ApiSet = SheetMusic.Api.Sets.ViewModels.ApiSet;

namespace SheetMusic.Api.Test.Audit;

/// <summary>Audit events of sets and their part files (#689).</summary>
public class SetAuditTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly Guid Sbb = TenantSeed.StavangerBrassBandOrganizationId;

    private HttpClient Client => factory.CreateClientWithTestToken(TestUser.Administrator);

    [Fact]
    public async Task SetChanges_ShouldBeRecordedOnce_AndOnlyWhenSomethingChanges()
    {
        var client = Client;
        var builder = new SetDataBuilder(client);
        var set = await builder.ProvisionSingleSetAsync();
        var request = builder.GetRequestSet(set.Id);

        (await client.PutAsJsonAsync($"sheetmusic/sets/{set.Id}", request)).StatusCode.Should().Be(HttpStatusCode.OK);
        request.Title = $"Changed {Guid.NewGuid():N}";
        (await client.PutAsJsonAsync($"sheetmusic/sets/{set.Id}", request)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"sheetmusic/sets/{set.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);

        var events = await EventsAsync(set.Id);
        events.Select(e => e.Action).Should().Equal("set.created", "set.updated", "set.deleted");
        events.Should().AllSatisfy(e =>
        {
            e.TargetType.Should().Be("set");
            e.OrganizationId.Should().Be(Sbb);
            e.ActorUserId.Should().Be(TestUser.Administrator.Identifier);
            e.Outcome.Should().Be(AuditOutcome.Succeeded);
        });
    }

    [Fact]
    public async Task PartFileChanges_ShouldRecordSetAndPartIds_IncludingRefusals()
    {
        var client = Client;
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(client).WithParts(3).ProvisionAsync();
        var (first, second, third) = (parts[0].Id, parts[1].Id, parts[2].Id);

        (await AddFileAsync(client, set, first)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await AddFileAsync(client, set, first)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await AddFileAsync(client, set, second)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await MoveAsync(client, set, first, second)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await MoveAsync(client, set, first, third)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"sheetmusic/sets/{set.Id}/parts/{third}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var events = (await EventsAsync(set.Id)).Where(e => e.Action != "set.created").ToList();
        events.Select(e => (e.Action, e.Outcome, e.ReasonCode, e.RouteIds)).Should().Equal(
            ("set.part-file.added", AuditOutcome.Succeeded, null, $"partId={first}"),
            ("set.part-file.added", AuditOutcome.Refused, "part-already-added", $"partId={first}"),
            ("set.part-file.added", AuditOutcome.Succeeded, null, $"partId={second}"),
            ("set.part-file.moved", AuditOutcome.Refused, "part-already-added", $"partId={first};replacementPartId={second}"),
            ("set.part-file.moved", AuditOutcome.Succeeded, null, $"partId={first};replacementPartId={third}"),
            ("set.part-file.deleted", AuditOutcome.Succeeded, null, $"partId={third}"));
        events.Should().OnlyContain(e => e.OrganizationId == Sbb);
    }

    [Fact]
    public async Task ZipImport_ShouldRecordOnlyWhatWasSaved_WhenItFailsHalfway()
    {
        var client = Client;
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(client).WithParts(2).ProvisionAsync();
        factory.BlobMock.Setup(blob => blob.AddMusicPartContentAsync(
                It.Is<PartRelatedToSet>(r => r.PartId == parts[1].Id), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Storage is down"));

        var response = await UploadZipAsync(client, set, "Unknown instrument", parts[0].Name, parts[1].Name);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await EventsAsync(set.Id)).Select(e => (e.Action, e.RouteIds)).Should().Equal(
            ("set.created", null),
            ("set.part-file.added", $"partId={parts[0].Id}"));
    }

    [Fact]
    public async Task ZipImport_ShouldRecordFilesAndTheMissingPartsUpdate()
    {
        var client = Client;
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();

        var response = await UploadZipAsync(client, set, part.Name, "Unknown instrument");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await EventsAsync(set.Id)).Select(e => e.Action).Should().Equal("set.created", "set.part-file.added", "set.updated");
    }

    [Fact]
    public async Task PdfImport_ShouldRecordEachSavedPart()
    {
        var client = Client;
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, part.Name, 0.98)]);
        using var pdf = new MemoryStream(TestPdf.Create());

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(pdf, client, $"sheetmusic/sets/{set.Id}/parts/pdf?api-version=2.0");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await EventsAsync(set.Id)).Where(e => e.Action == "set.part-file.added")
            .Should().ContainSingle().Which.RouteIds.Should().Be($"partId={part.Id}");
    }

    [Fact]
    public async Task SetEvents_ShouldBeInvisibleToAnotherOrganization()
    {
        var set = await new SetDataBuilder(Client).ProvisionSingleSetAsync();

        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<SheetMusicContext>>();
        await using var own = new SheetMusicContext(options, TestTenant.For(Sbb));
        await using var other = new SheetMusicContext(options, TestTenant.For(Guid.NewGuid()));

        (await own.AuditEvents.AnyAsync(e => e.TargetId == set.Id)).Should().BeTrue();
        (await other.AuditEvents.AnyAsync(e => e.TargetId == set.Id)).Should().BeFalse();
    }

    private static Task<HttpResponseMessage> AddFileAsync(HttpClient client, ApiSet set, Guid partId) =>
        FileUploader.UploadOneFileAndGetResponseFromStream(new MemoryStream(TestPdf.Create()), client,
            $"sheetmusic/sets/{set.Id}/parts/{partId}/content?api-version=2.0");

    private static Task<HttpResponseMessage> MoveAsync(HttpClient client, ApiSet set, Guid partId, Guid replacementPartId) =>
        client.PutAsJsonAsync($"sheetmusic/sets/{set.Id}/parts/{partId}?api-version=2.0", new { PartIdentifier = replacementPartId });

    private static async Task<HttpResponseMessage> UploadZipAsync(HttpClient client, ApiSet set, params string?[] partNames)
    {
        var zipStream = new MemoryStream();
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
        {
            foreach (var name in partNames)
            {
                using var entry = zip.CreateEntry($"{name}.pdf").Open();
                entry.Write(TestPdf.Create());
            }
        }

        zipStream.Position = 0;
        return await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, client, $"sheetmusic/sets/{set.Id}");
    }

    private async Task<List<AuditEvent>> EventsAsync(Guid setId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return await db.AuditEvents.IgnoreQueryFilters().Where(e => e.TargetId == setId).OrderBy(e => e.OccurredAt).ToListAsync();
    }
}
