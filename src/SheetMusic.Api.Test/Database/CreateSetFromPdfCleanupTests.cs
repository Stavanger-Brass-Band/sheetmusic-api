using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Commands;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>Cleaning up a failed PDF import on SQL Server, where the database cascades and rolls back (#538).</summary>
[Collection(Collections.SqlServer)]
public class CreateSetFromPdfCleanupTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private readonly Mock<IBlobClient> blobClient = new();
    private readonly TenantContext tenant = TestTenant.For(TenantSeed.StavangerBrassBandOrganizationId);

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();
        db.MusicParts.AddRange(new[] { "FLUTE", "OBOE" }.Select(name =>
            new MusicPart { Id = Guid.NewGuid(), Name = name, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId }));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task Cleanup_ShouldCascadeToSavedPartRows_WhenTheImportFailsAfterSavingThem()
    {
        var import = () => ImportAsync(new FailAfterSavingParts());

        await import.Should().ThrowAsync<InvalidOperationException>().WithMessage(FailAfterSavingParts.Message);
        (await db.SheetMusicSets.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.SheetMusicParts.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        blobClient.Verify(client => client.DeleteSetContentAsync(It.IsAny<Guid>(), TenantSeed.StavangerBrassBandOrganizationId), Times.Once);
        // The parts were saved before the failure was reported, so their events were too, and the removal undoes them.
        (await AuditActionsAsync()).Should().Equal(
            "set.created", "set.part-file.added", "set.part-file.added", "set.creation.reverted");
    }

    [Fact]
    public async Task Cleanup_ShouldKeepSetPartRowsAndBlobs_WhenTheDatabaseRollsBackTheRemoval()
    {
        // A restricting reference to the saved parts makes the set's cascading delete fail as a whole.
        var import = () => ImportAsync(new FailAfterSavingParts(() => db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE PartHolds (PartId uniqueidentifier NOT NULL REFERENCES SheetMusicParts (Id));
            INSERT INTO PartHolds SELECT Id FROM SheetMusicParts;
            """)));

        await import.Should().ThrowAsync<InvalidOperationException>().WithMessage(FailAfterSavingParts.Message);
        (await db.SheetMusicSets.IgnoreQueryFilters().CountAsync()).Should().Be(1);
        (await db.SheetMusicParts.IgnoreQueryFilters().CountAsync()).Should().Be(2);
        blobClient.Verify(client => client.DeleteSetContentAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()), Times.Never);
        // The set is still there, so the log must not say it was removed.
        (await AuditActionsAsync()).Should().NotContain("set.creation.reverted").And.Contain("set.created");
    }

    [Fact]
    public async Task Cleanup_ShouldStillRemoveTheSet_WhenTheRequestIsCancelledDuringAnUpload()
    {
        using var cancellation = new CancellationTokenSource();
        blobClient.SetupSequence(client => client.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .Returns(() =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(cancellation.Token);
            });

        var import = () => ImportAsync(cancellationToken: cancellation.Token);

        await import.Should().ThrowAsync<OperationCanceledException>();
        (await db.SheetMusicSets.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        blobClient.Verify(client => client.DeleteSetContentAsync(It.IsAny<Guid>(), TenantSeed.StavangerBrassBandOrganizationId), Times.Once);
        // The parts never reached the database.
        (await AuditActionsAsync()).Should().Equal("set.created", "set.creation.reverted");
    }

    private Task<List<string>> AuditActionsAsync() =>
        db.AuditEvents.IgnoreQueryFilters().OrderBy(e => e.OccurredAt).Select(e => e.Action).ToListAsync();

    private async Task ImportAsync(IInterceptor? interceptor = null, CancellationToken cancellationToken = default)
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null));
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        await using var context = new SheetMusicContext(options.Options, tenant);

        var recognizer = new Mock<IPdfPageHeaderRecognizer>();
        recognizer.Setup(r => r.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, "FLUTE", 1), new PdfPageHeader(2, "OBOE", 1)]);
        var nameExtractor = new Mock<IPdfPartNameExtractor>();
        nameExtractor.Setup(e => e.ExtractPartNamesAsync(It.IsAny<System.Collections.Generic.IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(["FLUTE", "OBOE"]);
        var metadataExtractor = new Mock<IPdfSetMetadataExtractor>();
        metadataExtractor.Setup(e => e.ExtractAsync(It.IsAny<System.Collections.Generic.IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PdfSetMetadata("Cleanup", null, null));
        var importer = new PdfPartsImportService(context, blobClient.Object, new SheetMusicAgent(Mock.Of<IChatClient>(), NullLogger<SheetMusicAgent>.Instance),
            new PartIndexUpdater(context, new FakeIndexAdminService(), NullLogger<PartIndexUpdater>.Instance), TestAuditLog.For(context));
        IRequestHandler<CreateSetFromPdf, SheetMusicSet> handler = new CreateSetFromPdf.Handler(context, blobClient.Object,
            new PdfPartSplitter(recognizer.Object, nameExtractor.Object), metadataExtractor.Object, importer,
            new ActiveBandScope(new HttpContextAccessor(), tenant, context), TestAuditLog.For(context), NullLogger<CreateSetFromPdf.Handler>.Instance);

        await handler.Handle(new CreateSetFromPdf(new MemoryStream(TestPdf.Create(pageCount: 2))), cancellationToken);
    }

    /// <summary>Reports the save that stored the part rows as failed, like a lost commit acknowledgement.</summary>
    private sealed class FailAfterSavingParts(Func<Task>? beforeFailing = null) : SaveChangesInterceptor
    {
        public const string Message = "Simulated failure after the parts were saved";
        private bool savingParts;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            savingParts = eventData.Context!.ChangeTracker.Entries<SheetMusicPart>().Any(entry => entry.State == EntityState.Added);
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (!savingParts)
                return result;

            if (beforeFailing is not null)
                await beforeFailing();

            throw new InvalidOperationException(Message);
        }
    }
}
