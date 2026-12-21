using Azure.Core;
using Azure.Core.Pipeline;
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
using System.IO;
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

    [Fact]
    public async Task RunAsync_FailsAndRemovesCopy_WhenVerificationDownloadDoesNotMatchSource()
    {
        var organizationId = Guid.NewGuid();
        PartRelatedToSet? part = null;
        var corruptTargetDownload = new OnResponsePolicy(
            message => part is not null && message.Request.Method == RequestMethod.Get && message.Request.Uri.Path.EndsWith(part.BlobPath),
            message =>
            {
                using var original = new MemoryStream();
                message.Response.ContentStream!.CopyTo(original);
                var corrupted = original.ToArray();
                corrupted[0] ^= 0xFF;
                message.Response.ContentStream = new MemoryStream(corrupted);
                return Task.CompletedTask;
            });
        var (container, db, job) = await CreateJobAsync(corruptTargetDownload);
        var set = AddSet(db, organizationId);
        await db.SaveChangesAsync();
        part = new PartRelatedToSet(set.Id, Guid.NewGuid(), organizationId);
        await UploadAsync(container, part.LegacyBlobPath, "source content");

        var report = await job.RunAsync();

        corruptTargetDownload.Fired.Should().BeTrue();
        report.Should().Be(new NoteBlobCopyReport(Copied: 0, Skipped: 0, Failed: 1));
        (await container.GetBlobClient(part.BlobPath).ExistsAsync()).Value.Should().BeFalse("an unverified copy must not be left for reads to prefer");
        (await container.GetBlobClient(part.LegacyBlobPath).ExistsAsync()).Value.Should().BeTrue();
    }

    [Fact]
    public async Task RunAsync_SkipsAndRemovesCopy_WhenSourceIsDeletedWhileCopying()
    {
        var organizationId = Guid.NewGuid();
        PartRelatedToSet? part = null;
        var deleteSourceAfterUpload = new OnResponsePolicy(
            message => part is not null && message.Request.Method == RequestMethod.Put && message.Request.Uri.Path.EndsWith(part.BlobPath),
            async _ => await azurite.CreateClientFromConnectionString().GetBlobContainerClient(containerName).DeleteBlobAsync(part!.LegacyBlobPath));
        var (container, db, job) = await CreateJobAsync(deleteSourceAfterUpload);
        var set = AddSet(db, organizationId);
        await db.SaveChangesAsync();
        part = new PartRelatedToSet(set.Id, Guid.NewGuid(), organizationId);
        await UploadAsync(container, part.LegacyBlobPath, "deleted part");

        var report = await job.RunAsync();

        deleteSourceAfterUpload.Fired.Should().BeTrue();
        report.Should().Be(new NoteBlobCopyReport(Copied: 0, Skipped: 1, Failed: 0));
        (await container.GetBlobClient(part.BlobPath).ExistsAsync()).Value.Should().BeFalse("a deleted part must not reappear at the organization path");
    }

    [Fact]
    public async Task RunAsync_SkipsAndKeepsNewerContent_WhenTargetIsReplacedWhileCopying()
    {
        var organizationId = Guid.NewGuid();
        PartRelatedToSet? part = null;
        var replaceTargetAfterUpload = new OnResponsePolicy(
            message => part is not null && message.Request.Method == RequestMethod.Put && message.Request.Uri.Path.EndsWith(part.BlobPath),
            async _ => await azurite.CreateClientFromConnectionString().GetBlobContainerClient(containerName).GetBlobClient(part!.BlobPath)
                .UploadAsync(BinaryData.FromString("newer upload"), overwrite: true));
        var (container, db, job) = await CreateJobAsync(replaceTargetAfterUpload);
        var set = AddSet(db, organizationId);
        await db.SaveChangesAsync();
        part = new PartRelatedToSet(set.Id, Guid.NewGuid(), organizationId);
        await UploadAsync(container, part.LegacyBlobPath, "stale");

        var report = await job.RunAsync();

        replaceTargetAfterUpload.Fired.Should().BeTrue();
        report.Should().Be(new NoteBlobCopyReport(Copied: 0, Skipped: 1, Failed: 0));
        (await container.GetBlobClient(part.BlobPath).DownloadContentAsync()).Value.Content.ToString().Should().Be("newer upload");
    }

    private readonly string containerName = $"sheet-music-{Guid.NewGuid():N}";

    private async Task<(BlobContainerClient Container, SheetMusicContext Db, NoteBlobCopyJob Job)> CreateJobAsync(HttpPipelinePolicy? policy = null)
    {
        var options = new BlobClientOptions();
        if (policy is not null)
            options.AddPolicy(policy, HttpPipelinePosition.PerCall);
        var serviceClient = azurite.CreateClientFromConnectionString(options);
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

    /// <summary>Runs <c>onResponse</c> once, after the first successful response to a request that <c>matches</c>.</summary>
    private sealed class OnResponsePolicy(Func<HttpMessage, bool> matches, Func<HttpMessage, Task> onResponse) : HttpPipelinePolicy
    {
        public bool Fired { get; private set; }

        public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            await ProcessNextAsync(message, pipeline);
            if (Fired || message.Response.IsError || !matches(message))
                return;
            Fired = true;
            await onResponse(message);
        }

        public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) =>
            ProcessAsync(message, pipeline).AsTask().GetAwaiter().GetResult();
    }
}
