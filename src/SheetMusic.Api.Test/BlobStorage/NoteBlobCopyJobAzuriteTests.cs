using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.BlobStorage;

[Collection(Collections.Azurite)]
public class NoteBlobCopyJobAzuriteTests(AzuriteFixture azurite)
{
    [Fact]
    public async Task RunAsync_CopiesLegacyBlobs_ReportsCounts_AndIsSafeToRerun()
    {
        var organizationId = Guid.NewGuid();
        var (container, db, job) = await CreateJobAsync();
        var set = AddSet(db, organizationId);
        var unownedSet = AddSet(db, null);
        var corruptSet = AddSet(db, organizationId);
        await db.SaveChangesAsync();

        var first = new PartRelatedToSet(set.Id, Guid.NewGuid(), organizationId);
        var second = new PartRelatedToSet(set.Id, Guid.NewGuid(), organizationId);
        var unowned = new PartRelatedToSet(unownedSet.Id, Guid.NewGuid(), null);
        var orphan = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), null);
        var corrupt = new PartRelatedToSet(corruptSet.Id, Guid.NewGuid(), organizationId);
        await UploadAsync(container, first.LegacyBlobPath, "first");
        await UploadAsync(container, second.LegacyBlobPath, "second");
        await UploadAsync(container, unowned.LegacyBlobPath, "unowned");
        await UploadAsync(container, orphan.LegacyBlobPath, "orphan");
        await UploadAsync(container, corrupt.LegacyBlobPath, "corrupt");
        await container.GetBlobClient(corrupt.LegacyBlobPath).SetHttpHeadersAsync(new BlobHttpHeaders { ContentType = "application/pdf", ContentHash = new byte[16] });
        await UploadAsync(container, $"profile-pictures/{Guid.NewGuid()}/picture.jpg", "not a note");

        var report = await job.RunAsync();

        report.Should().Be(new NoteBlobCopyReport(Copied: 2, Skipped: 2, Failed: 1));
        (await container.GetBlobClient(first.BlobPath).DownloadContentAsync()).Value.Content.ToString().Should().Be("first");
        (await container.GetBlobClient(second.BlobPath).DownloadContentAsync()).Value.Content.ToString().Should().Be("second");
        (await container.GetBlobClient(first.LegacyBlobPath).ExistsAsync()).Value.Should().BeTrue("legacy files are kept until #515");
        (await container.GetBlobClient(corrupt.BlobPath).ExistsAsync()).Value.Should().BeFalse();

        var rerun = await job.RunAsync();

        rerun.Should().Be(new NoteBlobCopyReport(Copied: 0, Skipped: 4, Failed: 1));
    }

    [Fact]
    public async Task RunAsync_DoesNotOverwriteNewerContentAtOrganizationPath()
    {
        var organizationId = Guid.NewGuid();
        var (container, db, job) = await CreateJobAsync();
        var set = AddSet(db, organizationId);
        await db.SaveChangesAsync();
        var part = new PartRelatedToSet(set.Id, Guid.NewGuid(), organizationId);
        await UploadAsync(container, part.LegacyBlobPath, "stale");
        await UploadAsync(container, part.BlobPath, "newer upload");

        var report = await job.RunAsync();

        report.Should().Be(new NoteBlobCopyReport(Copied: 0, Skipped: 1, Failed: 0));
        (await container.GetBlobClient(part.BlobPath).DownloadContentAsync()).Value.Content.ToString().Should().Be("newer upload");
    }

    private async Task<(BlobContainerClient Container, SheetMusicContext Db, NoteBlobCopyJob Job)> CreateJobAsync()
    {
        var containerName = $"sheet-music-{Guid.NewGuid():N}";
        var serviceClient = azurite.CreateClientFromConnectionString();
        var container = serviceClient.GetBlobContainerClient(containerName);
        await container.CreateIfNotExistsAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["BlobStorage:ContainerName"] = containerName })
            .Build();
        var db = new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        return (container, db, new NoteBlobCopyJob(serviceClient, configuration, db, NullLogger<NoteBlobCopyJob>.Instance));
    }

    private static SheetMusicSet AddSet(SheetMusicContext db, Guid? organizationId)
    {
        var set = new SheetMusicSet(Random.Shared.Next(1, int.MaxValue), $"Set {Guid.NewGuid()}") { Id = Guid.NewGuid(), OrganizationId = organizationId };
        db.SheetMusicSets.Add(set);
        return set;
    }

    private static Task UploadAsync(BlobContainerClient container, string name, string content) =>
        container.GetBlobClient(name).UploadAsync(BinaryData.FromString(content));
}
