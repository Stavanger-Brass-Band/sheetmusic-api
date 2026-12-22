using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Test.Infrastructure;
using Xunit;

namespace SheetMusic.Api.Test.Tests.Sets;

public sealed class PdfPartsImportServiceTests
{
    [Fact]
    public async Task ImportAsync_ShouldReuseLearnedAlias_WhenDetectedNameIsRepeated()
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var organizationId = Guid.NewGuid();
        await using var db = new SheetMusicContext(options, SheetMusic.Api.Test.Infrastructure.TestTenant.For(organizationId));
        var part = new MusicPart { Id = Guid.NewGuid(), Name = "Flute 1", Aliases = [], OrganizationId = organizationId };
        var set = new SheetMusicSet(1, "Test Set") { OrganizationId = organizationId };
        db.MusicParts.Add(part);
        db.SheetMusicSets.Add(set);
        await db.SaveChangesAsync();

        var chatClient = new Mock<IChatClient>();
        chatClient.Setup(client => client.GetResponseAsync(It.IsAny<System.Collections.Generic.IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, "{\"match\":\"Flute 1\"}")));
        var blobClient = new Mock<IBlobClient>();
        byte[]? uploadedContent = null;
        blobClient.Setup(client => client.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Callback<PartRelatedToSet, Stream, CancellationToken>((_, content, _) =>
            {
                using var copy = new MemoryStream();
                content.CopyTo(copy);
                uploadedContent = copy.ToArray();
            })
            .Returns(Task.CompletedTask);
        var service = new PdfPartsImportService(db, blobClient.Object, new SheetMusicAgent(chatClient.Object, NullLogger<SheetMusicAgent>.Instance),
            new PartIndexUpdater(db, new FakeIndexAdminService(), NullLogger<PartIndexUpdater>.Instance), TestAuditLog.For(db));
        var split = new PdfPartSplitResult([
            new PdfPartGroup("Flute one OCR", 1, 1, 1, "Test") { Content = CreatePdfContent() },
            new PdfPartGroup("Flute one OCR", 2, 2, 1, "Test") { Content = CreatePdfContent() },
        ], []);

        await service.ImportAsync(set, split, CancellationToken.None);

        db.MusicPartAliases.Should().ContainSingle(alias => alias.MusicPartId == part.Id && alias.Alias == "Flute one OCR");
        db.AuditEvents.Should().ContainSingle(e =>
            e.Action == "part.alias.added" && e.TargetId == part.Id && e.OrganizationId == organizationId);
        db.SheetMusicParts.Should().ContainSingle(setPart => setPart.SetId == set.Id && setPart.MusicPartId == part.Id);
        chatClient.Verify(client => client.GetResponseAsync(It.IsAny<System.Collections.Generic.IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()), Times.Once);
        blobClient.Verify(client => client.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Once);
        using var combined = PdfReader.Open(new MemoryStream(uploadedContent!), PdfDocumentOpenMode.Import);
        combined.PageCount.Should().Be(2);
    }

    [Fact]
    public async Task ImportAsync_ShouldIndexAllAliasedPartsInOneUpload_AndNoOthers()
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var organizationId = Guid.NewGuid();
        await using var db = new SheetMusicContext(options, TestTenant.For(organizationId));
        MusicPart NewPart(string name) => new() { Id = Guid.NewGuid(), Name = name, Indexable = true, Aliases = [], OrganizationId = organizationId };
        var flute = NewPart("Flute");
        var oboe = NewPart("Oboe");
        var tuba = NewPart("Tuba");
        var set = new SheetMusicSet(1, "Test Set") { OrganizationId = organizationId };
        db.MusicParts.AddRange(flute, oboe, tuba);
        db.SheetMusicSets.Add(set);
        await db.SaveChangesAsync();

        var chatClient = new Mock<IChatClient>();
        chatClient.Setup(client => client.GetResponseAsync(It.IsAny<System.Collections.Generic.IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((System.Collections.Generic.IEnumerable<ChatMessage> messages, ChatOptions? _, CancellationToken _) =>
            {
                var match = messages.Any(message => message.Text.Contains("Flute OCR")) ? "Flute" : "Oboe";
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, $"{{\"match\":\"{match}\"}}"));
            });
        var index = new FakeIndexAdminService();
        var service = new PdfPartsImportService(db, Mock.Of<IBlobClient>(), new SheetMusicAgent(chatClient.Object, NullLogger<SheetMusicAgent>.Instance),
            new PartIndexUpdater(db, index, NullLogger<PartIndexUpdater>.Instance), TestAuditLog.For(db));
        var split = new PdfPartSplitResult([
            new PdfPartGroup("Flute OCR", 1, 1, 1, "Test") { Content = CreatePdfContent() },
            new PdfPartGroup("Oboe OCR", 2, 2, 1, "Test") { Content = CreatePdfContent() },
            new PdfPartGroup("Tuba", 3, 3, 1, "Test") { Content = CreatePdfContent() },
        ], []);

        await service.ImportAsync(set, split, CancellationToken.None);

        index.UploadCallCount.Should().Be(1);
        index.UploadedDocuments.Select(p => p.Id).Should().BeEquivalentTo(flute.Id.ToString(), oboe.Id.ToString());
        index.UploadedDocuments.SelectMany(p => p.Aliases).Should().BeEquivalentTo("Flute OCR", "Oboe OCR");
        index.RemovedKeys.Should().BeEmpty();
    }

    private static byte[] CreatePdfContent()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var content = new MemoryStream();
        document.Save(content, false);
        return content.ToArray();
    }
}