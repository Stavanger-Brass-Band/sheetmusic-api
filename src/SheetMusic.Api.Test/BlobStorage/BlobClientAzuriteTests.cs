using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts.Queries;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Commands;
using SheetMusic.Api.Sets.Queries;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.BlobStorage;

/// <summary>
/// Exercises the real <see cref="BlobClient"/> against a real Azurite
/// container, rather than the <see cref="Moq.Mock{IBlobClient}"/> every other integration test uses (see
/// <see cref="SheetMusicWebAppFactory"/>). Without this, a storage-authentication regression - such as
/// the connection-string-vs-URI defect fixed in issue #249 - could pass the whole suite while being
/// fatal in production. See issue #250.
/// </summary>
[Collection(Collections.Azurite)]
public class BlobClientAzuriteTests(AzuriteFixture azurite)
{
    [Fact]
    public async Task RoundTripsContent_WhenBlobServiceClientBuiltFromConnectionString()
    {
        var blobClient = CreateBlobClient(azurite.CreateClientFromConnectionString());
        await AssertRoundTripsContentAsync(blobClient);
    }

    [Fact]
    public async Task RoundTripsContent_WhenBlobServiceClientBuiltFromServiceUriAndCredential()
    {
        var blobClient = CreateBlobClient(azurite.CreateClientFromServiceUri());
        await AssertRoundTripsContentAsync(blobClient);
    }

    [Fact]
    public async Task AddMusicPartContentAsync_ThrowsCancellation_WhenRequestIsCancelled()
    {
        var blobClient = CreateBlobClient(azurite.CreateClientFromConnectionString());
        await blobClient.EnsureContainerExistsAsync();
        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();

        Func<Task> upload = () => blobClient.AddMusicPartContentAsync(
            new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), null),
            new MemoryStream(Encoding.UTF8.GetBytes("content")),
            cancellationSource.Token);

        await upload.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task AddMusicPartContentAsync_CreatesContainer_WhenItDoesNotExist()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var container = serviceClient.GetBlobContainerClient("sheet-music");
        await container.DeleteIfExistsAsync();
        var blobClient = CreateBlobClient(serviceClient);
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), null);

        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("content")), CancellationToken.None);

        (await container.ExistsAsync()).Value.Should().BeTrue();
        (await blobClient.HasPdfFileAsync(identifier)).Should().BeTrue();
    }

    [Fact]
    public async Task AddMusicPartContentAsync_RecreatesContainer_WhenItWasDeletedAfterInitialization()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var container = serviceClient.GetBlobContainerClient("sheet-music");
        var blobClient = CreateBlobClient(serviceClient);
        await blobClient.EnsureContainerExistsAsync();
        await container.DeleteIfExistsAsync();
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), null);

        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("content")), CancellationToken.None);

        (await container.ExistsAsync()).Value.Should().BeTrue();
        (await blobClient.HasPdfFileAsync(identifier)).Should().BeTrue();
    }

    [Fact]
    public async Task AddMusicPartContentAsync_RecreatesContainer_WhenContentStreamIsNotSeekable()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var container = serviceClient.GetBlobContainerClient("sheet-music");
        var blobClient = CreateBlobClient(serviceClient);
        await blobClient.EnsureContainerExistsAsync();
        await container.DeleteIfExistsAsync();
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), null);
        await using var content = new NonSeekableStream(new MemoryStream(Encoding.UTF8.GetBytes("content")));

        await blobClient.AddMusicPartContentAsync(identifier, content, CancellationToken.None);

        (await container.ExistsAsync()).Value.Should().BeTrue();
        (await blobClient.HasPdfFileAsync(identifier)).Should().BeTrue();
    }

    [Fact]
    public async Task HasPdfFileAsync_ReturnsFalse_WhenContentIsInAnotherConfiguredContainer()
    {
        var blobServiceClient = azurite.CreateClientFromConnectionString();
        var source = CreateBlobClient(blobServiceClient, $"sheet-music-{Guid.NewGuid():N}");
        var isolated = CreateBlobClient(blobServiceClient, $"sheet-music-{Guid.NewGuid():N}");
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), null);

        await source.EnsureContainerExistsAsync();
        await source.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("content")), CancellationToken.None);

        (await isolated.HasPdfFileAsync(identifier)).Should().BeFalse();
    }

    [Fact]
    public async Task AddMusicPartContentAsync_DualWritesSameBytesToOrganizationAndLegacyPaths_AndOverwritesBothOnReupload()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var container = serviceClient.GetBlobContainerClient("sheet-music");
        var blobClient = CreateBlobClient(serviceClient);
        var organizationId = Guid.NewGuid();
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), organizationId);
        var organizationPath = container.GetBlobClient($"{organizationId}/{identifier.SetId}/{identifier.PartId}.pdf");
        var legacyPath = container.GetBlobClient($"{identifier.SetId}/{identifier.PartId}.pdf");

        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("first upload")), CancellationToken.None);

        (await organizationPath.DownloadContentAsync()).Value.Content.ToString().Should().Be("first upload");
        (await legacyPath.DownloadContentAsync()).Value.Content.ToString().Should().Be("first upload", "the legacy path is dual-written for rollback safety until #515");

        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("second")), CancellationToken.None);

        (await organizationPath.DownloadContentAsync()).Value.Content.ToString().Should().Be("second");
        (await legacyPath.DownloadContentAsync()).Value.Content.ToString().Should().Be("second", "a rollback must not serve the replaced PDF");
    }

    [Fact]
    public async Task AddMusicPartContentAsync_WritesOnlyLegacyPath_WhenSetHasNoOrganization()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var containerName = $"sheet-music-{Guid.NewGuid():N}";
        var blobClient = CreateBlobClient(serviceClient, containerName);
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), null);

        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("content")), CancellationToken.None);

        var names = new List<string>();
        await foreach (var blob in serviceClient.GetBlobContainerClient(containerName).GetBlobsAsync())
            names.Add(blob.Name);
        names.Should().Equal($"{identifier.SetId}/{identifier.PartId}.pdf");
    }

    [Fact]
    public async Task ChangePartOnSet_WritesReplacementToBothPaths_AndRemovesOldPartFromBoth()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var containerName = $"sheet-music-{Guid.NewGuid():N}";
        var container = serviceClient.GetBlobContainerClient(containerName);
        var blobClient = CreateBlobClient(serviceClient, containerName);
        var organizationId = Guid.NewGuid();
        var set = new SheetMusicSet(1, "Set") { OrganizationId = organizationId };
        var currentPart = new MusicPart { Id = Guid.NewGuid(), Name = "Current", Indexable = true, OrganizationId = organizationId };
        var replacementPart = new MusicPart { Id = Guid.NewGuid(), Name = "Replacement", Indexable = true, OrganizationId = organizationId };
        var assignment = new SheetMusicPart { Id = Guid.NewGuid(), SetId = set.Id, MusicPartId = currentPart.Id };
        await using var db = new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, TestTenant.For(organizationId));
        await db.AddRangeAsync(set, currentPart, replacementPart, assignment);
        await db.SaveChangesAsync();
        await blobClient.AddMusicPartContentAsync(new PartRelatedToSet(set.Id, currentPart.Id, organizationId), new MemoryStream(Encoding.UTF8.GetBytes("pdf")), CancellationToken.None);
        var mediator = new Mock<IMediator>();
        mediator.Setup(instance => instance.Send(It.IsAny<GetPartOnSet>(), It.IsAny<CancellationToken>())).ReturnsAsync(assignment);
        mediator.Setup(instance => instance.Send(It.IsAny<GetMusicPart>(), It.IsAny<CancellationToken>())).ReturnsAsync(replacementPart);

        await new ChangePartOnSet.Handler(db, mediator.Object, blobClient, TestAuditLog.For(db), NullLogger<ChangePartOnSet.Handler>.Instance)
            .Handle(new ChangePartOnSet(set.Id.ToString(), currentPart.Id.ToString(), replacementPart.Id.ToString()), CancellationToken.None);

        (await container.GetBlobClient($"{organizationId}/{set.Id}/{replacementPart.Id}.pdf").DownloadContentAsync()).Value.Content.ToString().Should().Be("pdf");
        (await container.GetBlobClient($"{set.Id}/{replacementPart.Id}.pdf").DownloadContentAsync()).Value.Content.ToString().Should().Be("pdf");
        (await container.GetBlobClient($"{organizationId}/{set.Id}/{currentPart.Id}.pdf").ExistsAsync()).Value.Should().BeFalse();
        (await container.GetBlobClient($"{set.Id}/{currentPart.Id}.pdf").ExistsAsync()).Value.Should().BeFalse("a rollback must not see the unassigned part");
    }

    [Fact]
    public async Task Reads_FallBackToLegacyPath_AndLogEachHit_WhenFileOnlyExistsAtLegacyPath()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var logger = new RecordingLogger<BlobClient>();
        var blobClient = CreateBlobClient(serviceClient, logger: logger);
        await blobClient.EnsureContainerExistsAsync();
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var content = Encoding.UTF8.GetBytes("legacy content");
        await serviceClient.GetBlobContainerClient("sheet-music").GetBlobClient($"{identifier.SetId}/{identifier.PartId}.pdf").UploadAsync(new BinaryData(content));

        (await blobClient.GetMusicPartContentAsync(identifier)).Should().Equal(content);
        await using (var stream = await blobClient.GetMusicPartContentStreamAsync(identifier))
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            copy.ToArray().Should().Equal(content);
        }
        (await blobClient.HasPdfFileAsync(identifier)).Should().BeTrue();

        logger.Warnings.Should().HaveCount(3).And.AllSatisfy(message => message.Should().Contain($"{identifier.SetId}/{identifier.PartId}.pdf"));
    }

    [Fact]
    public async Task Reads_PreferOrganizationPath_WhenFileExistsAtBothPaths()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var logger = new RecordingLogger<BlobClient>();
        var blobClient = CreateBlobClient(serviceClient, logger: logger);
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("new")), CancellationToken.None);
        await serviceClient.GetBlobContainerClient("sheet-music").GetBlobClient(identifier.LegacyBlobPath).UploadAsync(BinaryData.FromString("old"), overwrite: true);

        (await blobClient.GetMusicPartContentAsync(identifier)).Should().Equal(Encoding.UTF8.GetBytes("new"));
        logger.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task PartReads_ReportCallerCancellationAsCancellation_NotAsStorageFailure()
    {
        var blobClient = CreateBlobClient(azurite.CreateClientFromConnectionString());
        await blobClient.EnsureContainerExistsAsync();
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("content")), CancellationToken.None);
        await using var stream = await blobClient.GetMusicPartContentStreamAsync(identifier);
        var cancelled = new CancellationToken(canceled: true);

        var open = () => blobClient.GetMusicPartContentStreamAsync(identifier, cancelled);
        var read = () => stream.ReadAsync(new byte[16], cancelled).AsTask();

        var exists = () => blobClient.HasPdfFileAsync(identifier, cancelled);
        var download = () => blobClient.GetMusicPartContentAsync(identifier, cancelled);

        await download.Should().ThrowAsync<OperationCanceledException>();

        await open.Should().ThrowAsync<OperationCanceledException>();
        await read.Should().ThrowAsync<OperationCanceledException>();
        await exists.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task DeletePartContentAsync_RemovesBothPaths()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var container = serviceClient.GetBlobContainerClient("sheet-music");
        var blobClient = CreateBlobClient(serviceClient);
        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(Encoding.UTF8.GetBytes("new")), CancellationToken.None);
        await container.GetBlobClient(identifier.LegacyBlobPath).UploadAsync(BinaryData.FromString("old"), overwrite: true);

        await blobClient.DeletePartContentAsync(identifier);

        (await container.GetBlobClient(identifier.BlobPath).ExistsAsync()).Value.Should().BeFalse();
        (await container.GetBlobClient(identifier.LegacyBlobPath).ExistsAsync()).Value.Should().BeFalse();
    }

    [Fact]
    public async Task DeleteSetContentAsync_RemovesBothPrefixes_AndLeavesOtherSetsAlone()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var container = serviceClient.GetBlobContainerClient("sheet-music");
        var blobClient = CreateBlobClient(serviceClient);
        var organizationId = Guid.NewGuid();
        var setId = Guid.NewGuid();
        var newPart = new PartRelatedToSet(setId, Guid.NewGuid(), organizationId);
        var legacyPart = new PartRelatedToSet(setId, Guid.NewGuid(), organizationId);
        var otherSetPart = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), organizationId);
        await blobClient.AddMusicPartContentAsync(newPart, new MemoryStream(Encoding.UTF8.GetBytes("new")), CancellationToken.None);
        await blobClient.AddMusicPartContentAsync(otherSetPart, new MemoryStream(Encoding.UTF8.GetBytes("other")), CancellationToken.None);
        await container.GetBlobClient(legacyPart.LegacyBlobPath).UploadAsync(BinaryData.FromString("old"));

        await blobClient.DeleteSetContentAsync(setId, organizationId);

        (await container.GetBlobClient(newPart.BlobPath).ExistsAsync()).Value.Should().BeFalse();
        (await container.GetBlobClient(legacyPart.LegacyBlobPath).ExistsAsync()).Value.Should().BeFalse();
        (await container.GetBlobClient(otherSetPart.BlobPath).ExistsAsync()).Value.Should().BeTrue();
    }

    [Fact]
    public async Task DeleteOrganizationContentAsync_RemovesEverythingUnderThatOrganizationOnly()
    {
        var serviceClient = azurite.CreateClientFromConnectionString();
        var containerName = $"sheet-music-{Guid.NewGuid():N}";
        var container = serviceClient.GetBlobContainerClient(containerName);
        var blobClient = CreateBlobClient(serviceClient, containerName);
        await blobClient.EnsureContainerExistsAsync();
        var organizationId = Guid.NewGuid();
        var other = $"{Guid.NewGuid()}/logo/other.png";
        foreach (var name in new[] { $"{organizationId}/logo/logo.png", $"{organizationId}/{Guid.NewGuid()}/part.pdf", other })
            await container.GetBlobClient(name).UploadAsync(BinaryData.FromString("content"));

        await blobClient.DeleteOrganizationContentAsync(organizationId);

        var names = new List<string>();
        await foreach (var blob in container.GetBlobsAsync())
            names.Add(blob.Name);
        names.Should().Equal(other);
    }

    private static async Task AssertRoundTripsContentAsync(IBlobClient blobClient)
    {
        await blobClient.EnsureContainerExistsAsync();

        var identifier = new PartRelatedToSet(Guid.NewGuid(), Guid.NewGuid(), null);
        var content = Encoding.UTF8.GetBytes("Azurite round-trip content");

        await blobClient.AddMusicPartContentAsync(identifier, new MemoryStream(content), CancellationToken.None);

        (await blobClient.HasPdfFileAsync(identifier)).Should().BeTrue();

        var downloaded = await blobClient.GetMusicPartContentAsync(identifier);
        downloaded.Should().Equal(content);

        await blobClient.DeletePartContentAsync(identifier);

        (await blobClient.HasPdfFileAsync(identifier)).Should().BeFalse();
    }

    private sealed class NonSeekableStream(Stream innerStream) : Stream
    {
        public override bool CanRead => innerStream.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => innerStream.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => innerStream.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => innerStream.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => innerStream.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                innerStream.Dispose();
            base.Dispose(disposing);
        }
    }

    private static BlobClient CreateBlobClient(Azure.Storage.Blobs.BlobServiceClient blobServiceClient, string? containerName = null, ILogger<BlobClient>? logger = null)
    {
        var values = containerName is null
            ? []
            : new Dictionary<string, string?> { ["BlobStorage:ContainerName"] = containerName };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new BlobClient(blobServiceClient, configuration, logger ?? NullLogger<BlobClient>.Instance);
    }
}
