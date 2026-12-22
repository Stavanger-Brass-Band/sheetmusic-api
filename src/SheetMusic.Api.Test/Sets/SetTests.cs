using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PdfSharp.Pdf;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts.ViewModels;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Commands;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.Queries;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Test.Utility;
using ApiSet = SheetMusic.Api.Sets.ViewModels.ApiSet;
using ApiSetPart = SheetMusic.Api.Sets.ViewModels.ApiSheetMusicPart;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Sets;

[Collection(Collections.Set)]
public class SetTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    [Fact]
    public async Task CreateSetFromPdf_ShouldCreateSetAndPersistMatchedParts()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var parts = await new PartDataBuilder(client).WithParts(2).ProvisionAsync();
        var firstHeader = $"PDF OVERTURE COMPOSER {parts[0].Name}";
        var secondHeader = $"PDF OVERTURE COMPOSER {parts[1].Name}";
        var expectedHeaders = new[] { firstHeader, secondHeader };
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new PdfPageHeader(1, firstHeader, 0.98),
                new PdfPageHeader(2, secondHeader, 0.97),
            ]);
        factory.PartNameExtractorMock.Setup(extractor => extractor.ExtractPartNamesAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([parts[0].Name, parts[1].Name]);
        factory.SetMetadataExtractorMock.Setup(extractor => extractor.ExtractAsync(It.Is<IReadOnlyList<string>>(headers => headers.SequenceEqual(expectedHeaders)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PdfSetMetadata("PDF OVERTURE", "COMPOSER", null));
        factory.BlobMock.Invocations.Clear();
        await using var pdf = CreatePdf(pageCount: 2);

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(pdf, client, "sheetmusic/sets/pdf?api-version=2.0");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var createdSet = await response.Content.ReadFromJsonAsync<ApiSet>();
        createdSet!.Title.Should().Be("PDF OVERTURE");
        createdSet.ArchiveNumber.Should().BeGreaterThan(0);
        factory.SetMetadataExtractorMock.Verify(extractor => extractor.ExtractAsync(It.Is<IReadOnlyList<string>>(headers => headers.SequenceEqual(expectedHeaders)), It.IsAny<CancellationToken>()), Times.Once);
        factory.BlobMock.Verify(blob => blob.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AddPartsFromPdf_ShouldPersistMatchedParts_OnExistingSet()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, part.Name, 0.98)]);
        factory.BlobMock.Invocations.Clear();
        await using var pdf = CreatePdf(pageCount: 1);

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(pdf, client, $"sheetmusic/sets/{set.Id}/parts/pdf?api-version=2.0");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        factory.BlobMock.Verify(blob => blob.AddMusicPartContentAsync(It.Is<PartRelatedToSet>(relation => relation.SetId == set.Id && relation.PartId == part.Id), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddPartsFromPdf_ShouldImportParts_WhenNoteansvarlig()
    {
        var administratorClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var client = factory.CreateClientWithTestToken(TestUser.Noteansvarlig);
        var set = await new SetDataBuilder(administratorClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(administratorClient).ProvisionSinglePartAsync();
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, part.Name, 0.98)]);
        await using var pdf = CreatePdf(pageCount: 1);

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(pdf, client, $"sheetmusic/sets/{set.Id}/parts/pdf?api-version=2.0");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AddPartsFromPdf_ShouldPersistMatchedParts_WhenPartNameMatchesAlias()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();
        const string alias = "PDF import alias";
        await client.PostAsJsonAsync($"parts/{part.Id}/aliases?alias={Uri.EscapeDataString(alias)}", new { });
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, alias, 0.98)]);
        factory.BlobMock.Invocations.Clear();
        await using var pdf = CreatePdf(pageCount: 1);

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(pdf, client, $"sheetmusic/sets/{set.Id}/parts/pdf?api-version=2.0");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        factory.BlobMock.Verify(blob => blob.AddMusicPartContentAsync(It.Is<PartRelatedToSet>(relation => relation.SetId == set.Id && relation.PartId == part.Id), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateSetFromPdf_ShouldReturnBadRequest_WhenPdfIsInvalid()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        await using var invalidPdf = new MemoryStream([1, 2, 3]);

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(invalidPdf, client, "sheetmusic/sets/pdf?api-version=2.0");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreateSetFromPdf_ShouldRemoveSetBlobsAndLearnedAliases_WhenASecondPartUploadFails()
    {
        using var ownFactory = new SheetMusicWebAppFactory();

        var (response, parts) = await UploadPdfWithFailingSecondPartAsync(ownFactory);

        await AssertUploadFailureAsync(response);
        ownFactory.BlobMock.Verify(blob => blob.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        ownFactory.BlobMock.Verify(blob => blob.DeleteSetContentAsync(It.IsAny<Guid>(), TenantSeed.StavangerBrassBandOrganizationId), Times.Once);
        using var scope = ownFactory.TestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await db.SheetMusicSets.AnyAsync()).Should().BeFalse();
        var partIds = parts.Select(part => part.Id).ToList();
        (await db.MusicPartAliases.AnyAsync(alias => partIds.Contains(alias.MusicPartId))).Should().BeFalse();
    }

    [Fact]
    public async Task CreateSetFromPdf_ShouldRemoveSetAndReturnUploadError_WhenBlobCleanupFails()
    {
        using var ownFactory = new SheetMusicWebAppFactory();

        var (response, _) = await UploadPdfWithFailingSecondPartAsync(ownFactory, blob =>
            blob.Setup(b => b.DeleteSetContentAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()))
                .ThrowsAsync(new InvalidOperationException("Blob storage is unavailable")));

        await AssertUploadFailureAsync(response);
        using var scope = ownFactory.TestServices.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<SheetMusicContext>().SheetMusicSets.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task CreateSetFromPdf_ShouldKeepBlobsAndReturnUploadError_WhenRemovingTheSetFails()
    {
        using var ownFactory = new SheetMusicWebAppFactory();
        ownFactory.DbInterceptors.Add(new FailSetRemoval());

        var (response, _) = await UploadPdfWithFailingSecondPartAsync(ownFactory);

        await AssertUploadFailureAsync(response);
        ownFactory.BlobMock.Verify(blob => blob.DeleteSetContentAsync(It.IsAny<Guid>(), It.IsAny<Guid?>()), Times.Never);
        using var scope = ownFactory.TestServices.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<SheetMusicContext>().SheetMusicSets.CountAsync()).Should().Be(1);
    }

    /// <summary>Imports a two-part score whose parts are matched by AI (so aliases are pending) and fails the second upload.</summary>
    private static async Task<(HttpResponseMessage Response, List<ApiPart> Parts)> UploadPdfWithFailingSecondPartAsync(
        SheetMusicWebAppFactory ownFactory, Action<Mock<IBlobClient>>? arrangeBlob = null)
    {
        var client = ownFactory.CreateClientWithTestToken(TestUser.Administrator);
        var parts = await new PartDataBuilder(client).WithParts(2).ProvisionAsync();
        var headers = new[] { "FIRST OCR NAME", "SECOND OCR NAME" };
        ownFactory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, headers[0], 0.98), new PdfPageHeader(2, headers[1], 0.97)]);
        ownFactory.ChatClientMock.Setup(chat => chat.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<ChatMessage> messages, ChatOptions? _, CancellationToken _) =>
            {
                var match = parts[messages.Any(message => message.Text.Contains(headers[0])) ? 0 : 1].Name;
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { match })));
            });
        ownFactory.BlobMock.SetupSequence(blob => blob.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .ThrowsAsync(new BlobInteractionError("Upload failed", new IOException()));
        arrangeBlob?.Invoke(ownFactory.BlobMock);
        await using var pdf = CreatePdf(pageCount: 2);

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(pdf, client, "sheetmusic/sets/pdf?api-version=2.0");

        return (response, parts.ToList());
    }

    private static async Task AssertUploadFailureAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.FailedDependency, "the response was: {0}", body);
        body.Should().Contain(nameof(BlobInteractionError)).And.Contain("Upload failed");
    }

    private sealed class FailSetRemoval : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<SheetMusicSet>().Any(entry => entry.State == EntityState.Deleted)
                ? throw new InvalidOperationException("Database is unavailable")
                : ValueTask.FromResult(result);
    }

    [Theory]
    [InlineData("sheetmusic/sets/{0}")]
    [InlineData("sheetmusic/sets/{0}/parts/{1}/content?api-version=1.0")]
    public async Task Upload_ShouldReturnBadRequest_WhenFileFieldMissing(string endpoint)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();
        using var content = new MultipartFormDataContent { { new StringContent("value"), "notTheFile" } };

        var response = await client.PostAsync(string.Format(endpoint, set.Id, part.Name), content);

        await response.ShouldBeValidationProblemForAsync("file");
    }

    public static TheoryData<string?, string, string> RejectedMultipartRequests => new()
    {
        // No content type means the request is sent without a body.
        { null, "", "Not a multipart request" },
        { "multipart/form-data; boundary=b", "--b\r\nContent-Disposition: form-data; name=\"notTheFile\"\r\n\r\nvalue\r\n--b--\r\n", "No filename defined." },
        { "multipart/form-data; boundary=b", "--b--\r\n", "No sections in multipart defined" },
        { "multipart/form-data; boundary=b", "--b\r\nContent-Type: text/plain\r\n\r\nvalue\r\n--b--\r\n", "No content disposition in multipart defined" },
        { "multipart/form-data", "----\r\n", "Missing content-type boundary." },
        { $"multipart/form-data; boundary={new string('a', 129)}", "", "Multipart boundary length limit 128 exceeded." },
        { $"multipart/form-data; boundary={new string('a', 5000)}", "", "Multipart boundary length limit 128 exceeded." },
        { "multipart/form-data; boundary=a b", "", "Invalid content type." },
    };

    [Theory]
    [MemberData(nameof(RejectedMultipartRequests))]
    public async Task Upload_ShouldReturnProblemDetails_WhenMultipartRequestIsRejected(string? contentType, string payload, string detail)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();

        foreach (var endpoint in V2PdfUploadEndpoints(set.Id, part.Name))
        {
            using var content = contentType is null ? null : new ByteArrayContent(Encoding.ASCII.GetBytes(payload));
            content?.Headers.TryAddWithoutValidation("Content-Type", contentType);

            var response = await client.PostAsync(endpoint, content);

            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "{0} returned: {1}", endpoint, body);
            response.Content.Headers.ContentType!.MediaType.Should().Be("application/json", "{0} returned: {1}", endpoint, body);
            var problem = JsonSerializer.Deserialize<ProblemDetails>(body, JsonDefaults.Options);
            problem!.Status.Should().Be(StatusCodes.Status400BadRequest);
            problem.Type.Should().Be("MultipartFileError");
            problem.Title.Should().Be("MultipartFileError");
            problem.Detail.Should().Be(detail);
        }
    }

    [Theory]
    [InlineData("empty body")]
    [InlineData("unclosed file part")]
    [InlineData("unclosed part after the file")]
    public async Task Upload_ShouldReturnBadRequestAndStoreNothing_WhenMultipartBodyIsIncomplete(string scenario)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();
        // A readable PDF whose header matches a part, so only the multipart framing can stop the import.
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, part.Name, 0.98)]);
        await using var pdf = CreatePdf(pageCount: 1);
        byte[] unclosedFile =
        [
            .. Encoding.ASCII.GetBytes("--b\r\nContent-Disposition: form-data; name=\"file\"; filename=\"part.pdf\"\r\n\r\n"),
            .. pdf.ToArray(),
        ];
        byte[] payload = scenario switch
        {
            "empty body" => [],
            "unclosed file part" => unclosedFile,
            _ => [.. unclosedFile, .. Encoding.ASCII.GetBytes("\r\n--b\r\nContent-Disposition: form-data; name=\"extra\"\r\n\r\nvalue")],
        };
        string[] endpoints =
        [
            $"sheetmusic/sets/{set.Id}/parts/{part.Name}/content?api-version=2.0",
            "sheetmusic/sets/pdf?api-version=2.0",
            $"sheetmusic/sets/{set.Id}/parts/pdf?api-version=2.0",
        ];
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var setCount = await db.SheetMusicSets.IgnoreQueryFilters().CountAsync();
        factory.BlobMock.Invocations.Clear();

        foreach (var endpoint in endpoints)
        {
            using var content = new ByteArrayContent(payload);
            content.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=b");

            var response = await client.PostAsync(endpoint, content);

            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "{0} returned: {1}", endpoint, body);
            var problem = JsonSerializer.Deserialize<ProblemDetails>(body, JsonDefaults.Options);
            problem!.Status.Should().Be(StatusCodes.Status400BadRequest);
            problem.Type.Should().Be(nameof(InvalidMultipartBodyError));
        }

        factory.BlobMock.Invocations.Should().BeEmpty();
        (await db.SheetMusicSets.IgnoreQueryFilters().CountAsync()).Should().Be(setCount);
        (await db.SheetMusicParts.IgnoreQueryFilters().AnyAsync(item => item.SetId == set.Id)).Should().BeFalse();
    }

    [Theory]
    [InlineData("header too long")]
    [InlineData("too many headers")]
    [InlineData("header too long after the file")]
    public async Task Upload_ShouldReturnBadRequestAndStoreNothing_WhenMultipartPartHeadersAreOverTheLimits(string scenario)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, part.Name, 0.98)]);
        await using var pdf = CreatePdf(pageCount: 1);
        var longHeader = $"X-Long: {new string('a', 20_000)}\r\n";
        var manyHeaders = string.Concat(Enumerable.Range(0, 20).Select(i => $"X-{i}: a\r\n"));
        var fileHeaders = "Content-Disposition: form-data; name=\"file\"; filename=\"part.pdf\"\r\n" + scenario switch
        {
            "header too long" => longHeader,
            "too many headers" => manyHeaders,
            _ => "",
        };
        var trailingPart = scenario == "header too long after the file"
            ? $"\r\n--b\r\nContent-Disposition: form-data; name=\"extra\"\r\n{longHeader}\r\nvalue"
            : "";
        byte[] payload =
        [
            .. Encoding.ASCII.GetBytes($"--b\r\n{fileHeaders}\r\n"),
            .. pdf.ToArray(),
            .. Encoding.ASCII.GetBytes($"{trailingPart}\r\n--b--\r\n"),
        ];
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var setCount = await db.SheetMusicSets.IgnoreQueryFilters().CountAsync();
        factory.BlobMock.Invocations.Clear();

        foreach (var endpoint in V2PdfUploadEndpoints(set.Id, part.Name))
        {
            using var content = new ByteArrayContent(payload);
            content.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=b");

            var response = await client.PostAsync(endpoint, content);

            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "{0} returned: {1}", endpoint, body);
            var problem = JsonSerializer.Deserialize<ProblemDetails>(body, JsonDefaults.Options);
            problem!.Status.Should().Be(StatusCodes.Status400BadRequest);
            problem.Type.Should().Be(nameof(InvalidMultipartBodyError));
        }

        factory.BlobMock.Invocations.Should().BeEmpty();
        (await db.SheetMusicSets.IgnoreQueryFilters().CountAsync()).Should().Be(setCount);
        (await db.SheetMusicParts.IgnoreQueryFilters().AnyAsync(item => item.SetId == set.Id)).Should().BeFalse();
    }

    // Only a real server enforces the request size limit; the in-memory test host ignores it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_ShouldReturnPayloadTooLargeAndStoreNothing_WhenBodyIsOverTheRequestSizeLimit(bool chunked)
    {
        const int limit = 4096;
        using var baseFactory = new SheetMusicWebAppFactory();
        using var kestrelFactory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IStartupFilter>(new RequestBodyLimitStartupFilter(limit))));
        kestrelFactory.UseKestrel(0);
        using var client = kestrelFactory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(TestUser.Administrator));
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();
        using var scope = kestrelFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var setCount = await db.SheetMusicSets.IgnoreQueryFilters().CountAsync();
        baseFactory.BlobMock.Invocations.Clear();

        foreach (var endpoint in V2PdfUploadEndpoints(set.Id, part.Name))
        {
            using var file = new ByteArrayContent(new byte[limit * 2]);
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new MultipartFormDataContent { { file, "file", "part.pdf" } },
            };
            request.Headers.TransferEncodingChunked = chunked;

            var response = await client.SendAsync(request);

            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge, "{0} returned: {1}", endpoint, body);
            var problem = JsonSerializer.Deserialize<ProblemDetails>(body, JsonDefaults.Options);
            problem!.Status.Should().Be(StatusCodes.Status413PayloadTooLarge);
            problem.Type.Should().Be("RequestBodyTooLargeError");
        }

        baseFactory.BlobMock.Invocations.Should().BeEmpty();
        (await db.SheetMusicSets.IgnoreQueryFilters().CountAsync()).Should().Be(setCount);
        (await db.SheetMusicParts.IgnoreQueryFilters().AnyAsync(item => item.SetId == set.Id)).Should().BeFalse();
    }

    private static string[] V2PdfUploadEndpoints(Guid setId, string partName) =>
    [
        $"sheetmusic/sets/{setId}/parts/{partName}/content?api-version=2.0",
        "sheetmusic/sets/pdf?api-version=2.0",
        $"sheetmusic/sets/{setId}/parts/pdf?api-version=2.0",
    ];

    [Fact]
    public async Task AddPartContent_ShouldStoreWholeFile_WhenLargerThanTheInMemoryBuffer()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var set = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();
        var uploaded = TestPdf.Create(paddingBytes: 200_000);
        uploaded.Length.Should().BeGreaterThan(200_000);
        byte[]? stored = null;
        long? storedLength = null;
        factory.BlobMock.Setup(blob => blob.AddMusicPartContentAsync(It.Is<PartRelatedToSet>(relation => relation.SetId == set.Id), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Callback<PartRelatedToSet, Stream, CancellationToken>((_, content, _) =>
            {
                storedLength = content.Length - content.Position;
                stored = ReadContent(content);
            })
            .Returns(Task.CompletedTask);

        await using var file = new MemoryStream(uploaded);
        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(file, client, $"sheetmusic/sets/{set.Id}/parts/{part.Name}/content?api-version=2.0");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        storedLength.Should().Be(uploaded.Length);
        stored.Should().Equal(uploaded);
    }

    [Fact]
    public async Task CreateSetFromPdf_ShouldCreateSet_WhenNoteansvarlig()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Noteansvarlig);
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, "FLUTE", 0.98)]);
        await using var pdf = CreatePdf(pageCount: 1);

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(pdf, client, "sheetmusic/sets/pdf?api-version=2.0");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetSingleSet_AsMusikant_ShouldBeSuccessfull()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.GetAsync($"sheetmusic/sets/{testSet.ArchiveNumber}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetSingleSet_ShouldReturn401_WhenUnauthenticated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        var client = factory.CreateClient();
        var response = await client.GetAsync($"sheetmusic/sets/{testSet.ArchiveNumber}");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AskAgentAboutSet_ReturnsAnswer_WhenCallerCanAccessNamedSet()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.PostAsJsonAsync("sheetmusic/agent/chat", new
        {
            SetName = testSet.Title,
            Question = "Who composed this set?"
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Test agent answer");
    }

    [Fact]
    public async Task UpdateSet_ShouldBeForbidden_ForMusikantUser()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testBuilder = new SetDataBuilder(adminClient);
        var testSet = await testBuilder.ProvisionSingleSetAsync();
        var inputSet = testBuilder.GetRequestSet(testSet.Id);

        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        var response = await client.PutAsJsonAsync($"sheetmusic/sets/{testSet.ArchiveNumber}", inputSet);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task UpdateSet_ShouldBeSuccessfull()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testBuilder = new SetDataBuilder(adminClient);
        var testSet = await testBuilder.ProvisionSingleSetAsync();
        var inputSet = testBuilder.GetRequestSet(testSet.Id);

        inputSet.Title = $"{inputSet.Title} (updated)";
        var response = await adminClient.PutAsJsonAsync($"sheetmusic/sets/{testSet.ArchiveNumber}", inputSet);
        var body = response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UpdateSet_ShouldReturnUpdatedSet_WhenArchiveNumberIdentifierIsChanged()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var newArchiveNumber = await UnusedArchiveNumberAsync();

        var response = await adminClient.PutAsJsonAsync($"sheetmusic/sets/{testSet.ArchiveNumber}", new { testSet.Title, ArchiveNumber = newArchiveNumber });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
        apiSet!.Id.Should().Be(testSet.Id);
        apiSet.ArchiveNumber.Should().Be(newArchiveNumber);
    }

    [Fact]
    public async Task UpdateSet_ShouldReturnUpdatedSet_WhenTitleIdentifierIsChanged()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var newTitle = $"Renamed set - {Guid.NewGuid()}";

        var response = await adminClient.PutAsJsonAsync($"sheetmusic/sets/{Uri.EscapeDataString(testSet.Title!)}", new { Title = newTitle, testSet.ArchiveNumber });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
        apiSet!.Id.Should().Be(testSet.Id);
        apiSet.Title.Should().Be(newTitle);
    }

    [Fact]
    public async Task UpdateSet_ShouldReturn401_WhenUnauthenticated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testBuilder = new SetDataBuilder(adminClient);
        var testSet = await testBuilder.ProvisionSingleSetAsync();
        var inputSet = testBuilder.GetRequestSet(testSet.Id);

        var client = factory.CreateClient();
        var response = await client.PutAsJsonAsync($"sheetmusic/sets/{testSet.ArchiveNumber}", inputSet);
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SetDataBuilder_ShouldReturnOriginalRequest_WhenSetIsIdentifiedByResponseId()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testBuilder = new SetDataBuilder(adminClient);
        var createdSets = await testBuilder.WithSets(2).ProvisionAsync();

        foreach (var createdSet in createdSets)
        {
            var request = testBuilder.GetRequestSet(createdSet.Id);

            request.Title.Should().Be(createdSet.Title);
            request.Composer.Should().Be(createdSet.Composer);
        }
    }

    [Fact]
    public async Task AddNewSet_ShouldReturnConflict_WhenArchiveNumberAlreadyInUse()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        var response = await adminClient.PostAsJsonAsync("sheetmusic/sets", new
        {
            Title = $"Duplicate archive number set - {Guid.NewGuid()}",
            Composer = "Test",
            ArchiveNumber = testSet.ArchiveNumber
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AddNewSet_ShouldReturnBadRequest_WhenTitleIsMissing()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PostAsJsonAsync("sheetmusic/sets", new { });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AddNewSet_ShouldPersistRecordingUrl()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PostAsJsonAsync("sheetmusic/sets", new
        {
            Title = $"Set with recording - {Guid.NewGuid()}",
            RecordingUrl = "https://example.com/recording.mp3"
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
        apiSet.Should().NotBeNull();
        apiSet!.RecordingUrl.Should().Be("https://example.com/recording.mp3");
    }

    [Fact]
    public async Task AddNewSet_ShouldReturnTheNewSet_WhenTitleIsAlreadyInUse()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var existingSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        var response = await adminClient.PostAsJsonAsync("sheetmusic/sets", new { existingSet.Title });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
        apiSet!.Id.Should().NotBe(existingSet.Id);
        apiSet.ArchiveNumber.Should().NotBe(existingSet.ArchiveNumber);
    }

    [Theory]
    [InlineData("archive number in use")]
    [InlineData("unused number")]
    [InlineData("guid")]
    public async Task AddNewSet_ShouldReturnTheNewSet_WhenTitleLooksLikeAnotherIdentifier(string titleKind)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var existingSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var title = titleKind switch
        {
            "archive number in use" => existingSet.ArchiveNumber.ToString(),
            "unused number" => int.MaxValue.ToString(),
            // Leading digit keeps this title from affecting the title-ordering test on the shared database:
            // the database sorts case-insensitively, while the assertion compares ordinally.
            _ => "0" + Guid.NewGuid().ToString()[1..]
        };

        var response = await adminClient.PostAsJsonAsync("sheetmusic/sets", new { Title = title });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
        apiSet!.Id.Should().NotBe(existingSet.Id);
        apiSet.Title.Should().Be(title);
    }

    [Fact]
    public async Task AddNewSet_ShouldAssignSbbOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PostAsJsonAsync("sheetmusic/sets", new { Title = $"Tenant set - {Guid.NewGuid()}" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
        using var scope = factory.TestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var set = await db.SheetMusicSets.SingleAsync(s => s.Id == apiSet!.Id);
        set.OrganizationId.Should().Be(TenantSeed.StavangerBrassBandOrganizationId);
    }

    [Fact]
    public async Task AddNewSet_ShouldBeSuccessful_WhenArchiveNumberOnlyUsedInAnotherOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var otherOrganizationSet = await SeedSetInOtherOrganizationAsync(await UnusedArchiveNumberAsync());

        try
        {
            var response = await adminClient.PostAsJsonAsync("sheetmusic/sets", new { Title = $"Shared archive number - {Guid.NewGuid()}", otherOrganizationSet.ArchiveNumber });

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
            apiSet!.ArchiveNumber.Should().Be(otherOrganizationSet.ArchiveNumber);
        }
        finally
        {
            await RemoveSetAsync(otherOrganizationSet);
        }
    }

    [Fact]
    public async Task AddNewSet_ShouldAllocateNextArchiveNumberWithinOwnOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var sbbSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var otherOrganizationSet = await SeedSetInOtherOrganizationAsync(await UnusedArchiveNumberAsync());

        try
        {
            var response = await adminClient.PostAsJsonAsync("sheetmusic/sets", new { Title = $"Allocated archive number - {Guid.NewGuid()}" });

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
            apiSet!.ArchiveNumber.Should().Be(sbbSet.ArchiveNumber + 1);
        }
        finally
        {
            await RemoveSetAsync(otherOrganizationSet);
        }
    }

    [Fact]
    public async Task CreateSetFromPdf_ShouldAllocateNextArchiveNumberWithinOwnOrganization()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        var sbbSet = await new SetDataBuilder(client).ProvisionSingleSetAsync();
        var otherOrganizationSet = await SeedSetInOtherOrganizationAsync(await UnusedArchiveNumberAsync());
        factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, "FLUTE", 0.98)]);
        await using var pdf = CreatePdf(pageCount: 1);

        try
        {
            var response = await FileUploader.UploadOneFileAndGetResponseFromStream(pdf, client, "sheetmusic/sets/pdf?api-version=2.0");

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var createdSet = await response.Content.ReadFromJsonAsync<ApiSet>();
            createdSet!.ArchiveNumber.Should().Be(sbbSet.ArchiveNumber + 1);
        }
        finally
        {
            await RemoveSetAsync(otherOrganizationSet);
        }
    }

    [Fact]
    public async Task UpdateSet_ShouldReturnConflict_WhenArchiveNumberUsedByAnotherSetInSameOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testBuilder = new SetDataBuilder(adminClient);
        var sets = await testBuilder.WithSets(2).ProvisionAsync();

        var response = await adminClient.PutAsJsonAsync($"sheetmusic/sets/{sets[1].Id}", new { sets[1].Title, sets[0].ArchiveNumber });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task UpdateSet_ShouldBeSuccessful_WhenArchiveNumberOnlyUsedInAnotherOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var otherOrganizationSet = await SeedSetInOtherOrganizationAsync(await UnusedArchiveNumberAsync());

        try
        {
            var response = await adminClient.PutAsJsonAsync($"sheetmusic/sets/{testSet.Id}", new { testSet.Title, otherOrganizationSet.ArchiveNumber });

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var apiSet = await response.Content.ReadFromJsonAsync<ApiSet>();
            apiSet!.ArchiveNumber.Should().Be(otherOrganizationSet.ArchiveNumber);
        }
        finally
        {
            await RemoveSetAsync(otherOrganizationSet);
        }
    }

    /// <summary>Above every archive number in any organization, so the seeded set can't clash with sets other tests look up by number.</summary>
    private async Task<int> UnusedArchiveNumberAsync()
    {
        using var scope = factory.TestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return (await db.SheetMusicSets.MaxAsync(s => (int?)s.ArchiveNumber) ?? 0) + 1000;
    }

    private async Task<SheetMusicSet> SeedSetInOtherOrganizationAsync(int archiveNumber)
    {
        using var scope = factory.TestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var set = new SheetMusicSet(archiveNumber, $"Other organization set - {Guid.NewGuid()}") { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid() };
        db.SheetMusicSets.Add(set);
        await db.SaveChangesAsync();

        return set;
    }

    private async Task RemoveSetAsync(SheetMusicSet set)
    {
        using var scope = factory.TestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.SheetMusicSets.Remove(set);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task GetSetList_ShouldBeSuccessfull()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testData = await new SetDataBuilder(adminClient)
            .WithSets(100)
            .ProvisionAsync();

        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.GetAsync($"sheetmusic/sets");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await response.Content.ReadFromJsonAsync<List<ApiSet>>(JsonDefaults.Options);

        foreach (var testSet in testData)
        {
            items.Should().Contain(s => s.ArchiveNumber == testSet.ArchiveNumber && s.Title == testSet.Title);
        }
    }

    [Fact]
    public async Task GetSetList_WithOrderByTitleDescending_ShouldReturnSetsOrderedByTitleDescending()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        await new SetDataBuilder(adminClient)
            .WithSets(20)
            .ProvisionAsync();

        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.GetAsync("sheetmusic/sets?$orderby=title desc");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await response.Content.ReadFromJsonAsync<List<ApiSet>>(JsonDefaults.Options);

        items.Should().NotBeNull();
        items.Should().BeInDescendingOrder(s => s.Title);
    }

    [Fact]
    public async Task GetPartsForSet_ShouldBeSuccessfull()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient)
            .ProvisionSingleSetAsync();

        var testParts = await new PartDataBuilder(adminClient)
            .WithParts(30)
            .ProvisionAsync();

        foreach (var part in testParts)
        {
            await AddPartToSetAsync(testSet, part);
        }

        var partsResponse = await adminClient.GetAsync($"sheetmusic/sets/{testSet.Id}/parts");
        partsResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await partsResponse.Content.ReadFromJsonAsync<ApiSet>();

        foreach (var part in testParts)
        {
            items.Should().NotBeNull();
            var item = items?.Parts?.FirstOrDefault(s => s.Name == part.Name);
            item.Should().NotBeNull();
            item?.SetId.Should().Be(testSet.Id);
        }
    }

    [Fact]
    public async Task DeletePartOnSet_ShouldBeSuccessfull()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient)
            .ProvisionSingleSetAsync();

        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await AddPartToSetAsync(testSet, part);

        var response = await adminClient.DeleteAsync($"sheetmusic/sets/{testSet.Id}/parts/{part.Id}");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        factory.BlobMock.Verify(b => b.DeletePartContentAsync(It.Is<PartRelatedToSet>(r => r.SetId == testSet.Id && r.PartId == part.Id && r.OrganizationId == TenantSeed.StavangerBrassBandOrganizationId)), Times.Once);
    }

    [Fact]
    public async Task DeletePartOnSet_ShouldRemovePart_WhenBlobCleanupFails()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await AddPartToSetAsync(testSet, part);
        factory.BlobMock.Setup(b => b.DeletePartContentAsync(It.Is<PartRelatedToSet>(r => r.SetId == testSet.Id && r.PartId == part.Id)))
            .ThrowsAsync(new InvalidOperationException("Blob storage is unavailable"));

        var response = await adminClient.DeleteAsync($"sheetmusic/sets/{testSet.Id}/parts/{part.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await adminClient.DeleteAsync($"sheetmusic/sets/{testSet.Id}/parts/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeletePartOnSet_ShouldReturn404_WhenRelationshipDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.DeleteAsync($"sheetmusic/sets/{testSet.Id}/parts/{part.Id}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetSinglePartOnSet_ShouldBeSuccessfull()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient)
            .ProvisionSingleSetAsync();

        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var setPart = await AddPartToSetAsync(testSet, part);
        setPart.Should().NotBeNull();
        setPart!.SetId.Should().Be(testSet.Id);
        setPart.MusicPartId.Should().Be(part.Id);
    }

    [Fact]
    public async Task GetSinglePartOnSet_ShouldReturn404_WhenSetDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.GetAsync($"sheetmusic/sets/nonexistent-set-xyz/parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetSinglePartOnSet_ShouldReturn404_WhenPartDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        var response = await adminClient.GetAsync($"sheetmusic/sets/{testSet.Id}/parts/nonexistent-part-xyz");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteSet_ShouldBeSuccessfull()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient)
            .ProvisionSingleSetAsync();

        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await AddPartToSetAsync(testSet, part);

        var response = await adminClient.DeleteAsync($"sheetmusic/sets/{testSet.ArchiveNumber}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        factory.BlobMock.Verify(b => b.DeleteSetContentAsync(testSet.Id, TenantSeed.StavangerBrassBandOrganizationId), Times.Once);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task DeleteSet_ShouldRemoveCategoryLinksOnly_WhenSetHasCategories(string apiVersion)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var otherSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var categories = new[] { "shared", "own" }.Select(name => new Category
        {
            Id = Guid.NewGuid(),
            Name = $"{name}-{Guid.NewGuid():N}",
            OrganizationId = TenantSeed.StavangerBrassBandOrganizationId
        }).ToArray();
        var categoryIds = categories.Select(c => c.Id).ToArray();
        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Categories.AddRange(categories);
            await db.SaveChangesAsync();
        }

        foreach (var (setId, categoryId) in new[] { (testSet.Id, categoryIds[0]), (testSet.Id, categoryIds[1]), (otherSet.Id, categoryIds[0]) })
        {
            var assigned = await adminClient.PostAsJsonAsync($"sheetmusic/sets/{setId}/categories", new { CategoryIdentifier = categoryId.ToString() });
            assigned.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var response = await adminClient.DeleteAsync($"sheetmusic/sets/{testSet.Id}?api-version={apiVersion}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var verifyScope = factory.TestServices.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await verifyDb.SheetMusicSets.IgnoreQueryFilters().AnyAsync(s => s.Id == testSet.Id)).Should().BeFalse();
        (await verifyDb.Categories.IgnoreQueryFilters().CountAsync(c => categoryIds.Contains(c.Id))).Should().Be(2);
        var links = await verifyDb.SheetMusicCategories.IgnoreQueryFilters().Where(sc => categoryIds.Contains(sc.CategoryId)).ToListAsync();
        links.Should().ContainSingle().Which.Should().Match<SheetMusicCategory>(sc => sc.SheetMusicSetId == otherSet.Id && sc.CategoryId == categoryIds[0]);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public async Task DeleteSet_ShouldRemoveProjectLinksOnly_WhenSetIsInProjects(string apiVersion)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var otherSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        // Two bands, so links through every band of the set's organization are covered.
        var projects = new[] { TenantSeed.SbbBandId, TenantSeed.SbbUngBandId }.Select(bandId => new Project
        {
            Id = Guid.NewGuid(),
            Name = $"Delete set {Guid.NewGuid():N}",
            StartDate = DateTime.UtcNow,
            EndDate = DateTime.UtcNow.AddDays(1),
            BandId = bandId
        }).ToArray();
        var projectIds = projects.Select(p => p.Id).ToArray();
        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Projects.AddRange(projects);
            db.ProjectSheetMusicSets.AddRange(
                new[] { (projectIds[0], testSet.Id), (projectIds[1], testSet.Id), (projectIds[0], otherSet.Id) }
                    .Select(link => new ProjectSheetMusicSet { Id = Guid.NewGuid(), ProjectId = link.Item1, SheetMusicSetId = link.Item2 }));
            await db.SaveChangesAsync();
        }

        var response = await adminClient.DeleteAsync($"sheetmusic/sets/{testSet.Id}?api-version={apiVersion}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var verifyScope = factory.TestServices.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        (await verifyDb.Projects.IgnoreQueryFilters().CountAsync(p => projectIds.Contains(p.Id))).Should().Be(2);
        var links = await verifyDb.ProjectSheetMusicSets.IgnoreQueryFilters().Where(ps => projectIds.Contains(ps.ProjectId)).ToListAsync();
        links.Should().ContainSingle().Which.Should().Match<ProjectSheetMusicSet>(ps => ps.SheetMusicSetId == otherSet.Id && ps.ProjectId == projectIds[0]);
    }

    [Fact]
    public async Task DeleteSet_ShouldRemoveSet_WhenBlobCleanupFails()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        factory.BlobMock.Setup(b => b.DeleteSetContentAsync(testSet.Id, It.IsAny<Guid?>()))
            .ThrowsAsync(new InvalidOperationException("Blob storage is unavailable"));

        var response = await adminClient.DeleteAsync($"sheetmusic/sets/{testSet.ArchiveNumber}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await adminClient.GetAsync($"sheetmusic/sets/{testSet.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteSet_ShouldReturn404_WhenSetDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.DeleteAsync("sheetmusic/sets/nonexistent-set-xyz");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteSet_ShouldReturn401_WhenUnauthenticated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        var client = factory.CreateClient();
        var response = await client.DeleteAsync($"sheetmusic/sets/{testSet.ArchiveNumber}");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetSet_ShouldResolveOwnSetByArchiveNumberAndTitle_WhenAnotherOrganizationUsesTheSameValues()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var archiveNumber = Random.Shared.Next(100_000, 900_000);
        var title = $"Shared title {Guid.NewGuid():N}";
        var other = new SheetMusicSet(archiveNumber, title) { OrganizationId = Guid.NewGuid() };
        var own = new SheetMusicSet(archiveNumber, title) { OrganizationId = TenantSeed.StavangerBrassBandOrganizationId };
        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            // The other organization's set is added first so an unscoped lookup would pick it
            db.SheetMusicSets.Add(other);
            db.SheetMusicSets.Add(own);
            await db.SaveChangesAsync();
        }

        foreach (var identifier in new[] { archiveNumber.ToString(), Uri.EscapeDataString(title) })
        {
            var response = await adminClient.GetAsync($"sheetmusic/sets/{identifier}");

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadFromJsonAsync<ApiSet>(JsonDefaults.Options))!.Id.Should().Be(own.Id);
        }
    }

    [Fact]
    public async Task GetSet_ShouldReturnNotFound_WhenSetWithIdentifierOnlyExistsInAnotherOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var archiveNumber = Random.Shared.Next(100_000, 900_000);
        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.SheetMusicSets.Add(new SheetMusicSet(archiveNumber, $"Foreign {Guid.NewGuid():N}") { OrganizationId = Guid.NewGuid() });
            await db.SaveChangesAsync();
        }

        var response = await adminClient.GetAsync($"sheetmusic/sets/{archiveNumber}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetPart_ShouldResolveOwnPartByName_WhenAnotherOrganizationUsesTheSameName()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var name = $"Shared part {Guid.NewGuid():N}";
        var other = new MusicPart { Id = Guid.NewGuid(), Name = name, OrganizationId = Guid.NewGuid() };
        var own = new MusicPart { Id = Guid.NewGuid(), Name = name, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId };
        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.MusicParts.Add(other);
            db.MusicParts.Add(own);
            await db.SaveChangesAsync();
        }

        var response = await adminClient.GetAsync($"parts/{Uri.EscapeDataString(name)}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options))!.Id.Should().Be(own.Id);
    }

    [Fact]
    public async Task GetSinglePartFile_ShouldBeSuccessfull()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient)
            .ProvisionSingleSetAsync();

        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await AddPartToSetAsync(testSet, part);

        var token = await GetDownloadTokenAsync(testSet);

        var anonymousClient = factory.CreateClient();
        var response = await anonymousClient.GetAsync($"sheetmusic/sets/{testSet.Title}/parts/{part.Name}/pdf?downloadToken={token}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        factory.BlobMock.Verify(b => b.GetMusicPartContentAsync(It.Is<PartRelatedToSet>(r => r.SetId == testSet.Id && r.PartId == part.Id &&         r.OrganizationId == TenantSeed.StavangerBrassBandOrganizationId), It.Is<CancellationToken>(t => t.CanBeCanceled)), Times.Once);
        (await anonymousClient.GetAsync($"sheetmusic/sets/{testSet.Title}/parts/{part.Name}/pdf?downloadToken={token}"))
            .StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetPartsAsZip_ShouldAllowEachIssuedTokenToBeUsedOnce()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var otherSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var firstToken = await GetDownloadTokenAsync(testSet);
        var secondToken = await GetDownloadTokenAsync(testSet);
        var anonymousClient = factory.CreateClient();

        (await anonymousClient.GetAsync($"sheetmusic/sets/{otherSet.Id}/zip?downloadToken={firstToken}")).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await anonymousClient.GetAsync($"sheetmusic/sets/{testSet.Id}/zip?downloadToken={firstToken}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await anonymousClient.GetAsync($"sheetmusic/sets/{testSet.Id}/zip?downloadToken={firstToken}")).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await anonymousClient.GetAsync($"sheetmusic/sets/{testSet.Id}/zip?downloadToken={secondToken}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UploadPartsForSet_ShouldReturn404_WhenSetDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var parts = await new PartDataBuilder(adminClient).WithParts(1).ProvisionAsync();

        using var memoryStream = new MemoryStream();
        using (var zip = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry($"{parts[0].Name}.pdf");
            using var entryStream = entry.Open();
            await entryStream.WriteAsync(Encoding.UTF8.GetBytes("content"));
        }
        await memoryStream.FlushAsync();
        memoryStream.Position = 0;

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(memoryStream, adminClient, "sheetmusic/sets/nonexistent-set-xyz");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddPartContent_ShouldReturn404_WhenSetDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await FileUploader.UploadOneFileAndGetResponse($"{part.Name}.pdf", "content", adminClient, $"sheetmusic/sets/nonexistent-set-xyz/parts/{part.Name}/content?api-version=2.0");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddPartContent_ShouldReturn404_WhenPartDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        var response = await FileUploader.UploadOneFileAndGetResponse("nonexistent-part.pdf", "content", adminClient, $"sheetmusic/sets/{testSet.Id}/parts/nonexistent-part-xyz/content?api-version=2.0");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddPartContent_ShouldReturnConflict_WhenPartAlreadyAddedToSet()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await AddPartToSetAsync(testSet, part);

        var response = await FileUploader.UploadOneFileAndGetResponse($"{part.Name}-duplicate.pdf", "content", adminClient, $"sheetmusic/sets/{testSet.Id}/parts/{part.Name}/content?api-version=2.0");
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("1.0", "")]
    [InlineData("2.0", "")]
    [InlineData("1.0", "plain text")]
    [InlineData("2.0", "plain text")]
    [InlineData("2.0", "%PDF-1.4 truncated")]
    public async Task AddPartContent_ShouldRejectAndStoreNothing_WhenFileIsNotAPdf(string apiVersion, string content)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var endpoint = $"sheetmusic/sets/{testSet.Id}/parts/{part.Name}/content?api-version={apiVersion}";
        factory.BlobMock.Invocations.Clear();

        var response = await FileUploader.UploadOneFileAndGetResponse($"{part.Name}.pdf", content, adminClient, endpoint);

        await AssertInvalidPdfAsync(response);
        await AssertNothingStoredAsync(adminClient, testSet);
        (await FileUploader.UploadOneFile($"{part.Name}.pdf", TestPdf.Create(), adminClient, endpoint)).Should().BeTrue();
    }

    [Fact]
    public async Task AddPartContent_ShouldAcceptPdf_WithOwnerPasswordRestrictions()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var uploaded = await FileUploader.UploadOneFile($"{part.Name}.pdf", TestPdf.Create(ownerPassword: "owner"), adminClient,
            $"sheetmusic/sets/{testSet.Id}/parts/{part.Name}/content?api-version=2.0");

        uploaded.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain text")]
    public async Task UploadPartsForSet_ShouldRejectWholeZip_WhenAnEntryIsNotAPdf(string invalidContent)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        factory.BlobMock.Invocations.Clear();
        using var zipStream = CreateZip(
            ($"{parts[0].Name}.pdf", TestPdf.Create()),
            ($"unknown-{Guid.NewGuid():N}.pdf", TestPdf.Create()),
            ($"{parts[1].Name}.pdf", Encoding.UTF8.GetBytes(invalidContent)));

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        await AssertInvalidPdfAsync(response);
        await AssertNothingStoredAsync(adminClient, testSet);
    }

    [Fact]
    public async Task UploadPartsForSet_ShouldReturn400_WhenZipHasNoEntries()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        using var zipStream = CreateZip();

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        await AssertEmptyZipAsync(response);
    }

    [Fact]
    public async Task UploadPartsForSet_ShouldReturn400_WhenZipHasOnlyDirectoryEntries()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        using var zipStream = CreateZip(("parts/", []), ("parts/brass/", []));

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        await AssertEmptyZipAsync(response);
    }

    private static async Task AssertEmptyZipAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Type.Should().Be("EmptyPartsZipError");
    }

    [Fact]
    public async Task UploadPartsForSet_ShouldIgnoreOperatingSystemMetadataEntries()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        using var zipStream = CreateZip(
            ($"{part.Name}.pdf", TestPdf.Create()),
            ($"__MACOSX/._{part.Name}.pdf", [1, 2, 3]),
            (".DS_Store", [1, 2, 3]));

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var set = await adminClient.GetFromJsonAsync<ApiSet>($"sheetmusic/sets/{testSet.Id}/parts");
        set!.Parts.Should().ContainSingle(setPart => setPart.MusicPartId == part.Id);
    }

    [Theory]
    [InlineData("part-already-on-set")]
    [InlineData("same-part-twice")]
    [InlineData("same-unknown-name-matched-by-ai-twice")]
    [InlineData("ai-match-and-exact-name")]
    public async Task UploadPartsForSet_ShouldReturn409AndStoreNothing_WhenAPartWouldBeAddedTwice(string conflict)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(3).ProvisionAsync();
        var aiName = $"ai-{Guid.NewGuid():N}";
        SetupAiPartMatch(aiName, parts[0].Name!);
        if (conflict == "part-already-on-set")
            await AddPartToSetAsync(testSet, parts[2]);
        var conflictingEntry = conflict switch
        {
            "part-already-on-set" => $"{parts[2].Name}.pdf",
            "same-part-twice" => $"copy/{parts[1].Name}.pdf",
            "same-unknown-name-matched-by-ai-twice" => $"copy/{aiName}.pdf",
            _ => $"{parts[0].Name}.pdf"
        };
        factory.BlobMock.Invocations.Clear();
        using var zipStream = CreateZip(
            ($"{aiName}.pdf", TestPdf.Create()),
            ($"unknown-{Guid.NewGuid():N}.pdf", TestPdf.Create()),
            ($"{parts[1].Name}.pdf", TestPdf.Create()),
            (conflictingEntry, TestPdf.Create()));

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Type.Should().Be(nameof(MusicSetPartAlreadyAddedError));
        factory.BlobMock.Verify(blob => blob.AddMusicPartContentAsync(It.Is<PartRelatedToSet>(relation => relation.SetId == testSet.Id), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Never);
        var set = await adminClient.GetFromJsonAsync<ApiSet>($"sheetmusic/sets/{testSet.Id}/parts");
        set!.Parts!.Select(setPart => setPart.MusicPartId).Should().Equal(conflict == "part-already-on-set" ? [parts[2].Id] : Array.Empty<Guid>());
        set.MissingParts.Should().BeNullOrEmpty();
        (await GetAliasesAsync(aiName)).Should().BeEmpty();
    }

    [Fact]
    public async Task UploadPartsForSet_ShouldAddPartAndAlias_WhenEntryIsMatchedByAi()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var aiName = $"ai-{Guid.NewGuid():N}";
        SetupAiPartMatch(aiName, part.Name!);
        using var zipStream = CreateZip(($"{aiName}.pdf", TestPdf.Create()));

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var set = await adminClient.GetFromJsonAsync<ApiSet>($"sheetmusic/sets/{testSet.Id}/parts");
        set!.Parts.Should().ContainSingle(setPart => setPart.MusicPartId == part.Id);
        (await GetAliasesAsync(aiName)).Should().ContainSingle(alias => alias.MusicPartId == part.Id && alias.Enabled);
    }

    [Fact]
    public async Task UploadPartsForSet_ShouldIndexAliasedPartsInOneUpload()
    {
        var (adminClient, testSet, parts, aiNames) = await ArrangeAiMatchedUploadAsync();
        var index = factory.FakeIndexAdmin;
        var uploadsBefore = index.UploadCallCount;
        var documentsBefore = index.UploadedDocuments.Count;
        using var zipStream = CreateZip(($"{aiNames[0]}.pdf", TestPdf.Create()), ($"{aiNames[1]}.pdf", TestPdf.Create()),
            ($"{parts[2].Name}.pdf", TestPdf.Create()));

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        index.UploadCallCount.Should().Be(uploadsBefore + 1);
        var uploaded = index.UploadedDocuments.Skip(documentsBefore).ToList();
        uploaded.Select(p => p.Id).Should().BeEquivalentTo(parts[0].Id.ToString(), parts[1].Id.ToString());
        uploaded.Single(p => p.Id == parts[0].Id.ToString()).Aliases.Should().Contain(aiNames[0]);
        uploaded.Single(p => p.Id == parts[1].Id.ToString()).Aliases.Should().Contain(aiNames[1]);
    }

    [Fact]
    public async Task UploadPartsForSet_ShouldIndexSavedAliases_WhenALaterEntryFails()
    {
        var (adminClient, testSet, parts, aiNames) = await ArrangeAiMatchedUploadAsync();
        factory.BlobMock.Setup(blob => blob.AddMusicPartContentAsync(
                It.Is<PartRelatedToSet>(relation => relation.SetId == testSet.Id && relation.PartId == parts[2].Id),
                It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Storage is down"));
        using var zipStream = CreateZip(($"{aiNames[0]}.pdf", TestPdf.Create()), ($"{parts[2].Name}.pdf", TestPdf.Create()));

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zipStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        factory.FakeIndexAdmin.PartIndexItems.Should().ContainSingle(p => p.Id == parts[0].Id.ToString())
            .Which.Aliases.Should().Contain(aiNames[0]);
    }

    private async Task<(HttpClient Client, ApiSet Set, List<ApiPart> Parts, string[] AiNames)> ArrangeAiMatchedUploadAsync()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var builder = new PartDataBuilder(adminClient).WithParts(3);
        builder.PartRequests.ForEach(part => part.Indexable = true);
        var parts = await builder.ProvisionAsync();
        var aiNames = new[] { $"ai-{Guid.NewGuid():N}", $"ai-{Guid.NewGuid():N}" };
        SetupAiPartMatch(aiNames[0], parts[0].Name!);
        SetupAiPartMatch(aiNames[1], parts[1].Name!);
        return (adminClient, testSet, parts, aiNames);
    }

    private void SetupAiPartMatch(string fileName, string partName)
    {
        var chatClient = Mock.Get(factory.Services.GetRequiredService<IChatClient>());
        chatClient.Setup(client => client.GetResponseAsync(
                It.Is<IEnumerable<ChatMessage>>(messages => messages.Any(message => message.Text.Contains(fileName))),
                It.IsAny<ChatOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { match = partName }))));
    }

    private async Task<List<MusicPartAlias>> GetAliasesAsync(string aliasName)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return await db.MusicPartAliases.Where(alias => alias.Alias == aliasName).ToListAsync();
    }

    private static MemoryStream CreateZip(params (string Name, byte[] Content)[] entries)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var (name, content) in entries)
            {
                using var entryStream = zip.CreateEntry(name).Open();
                entryStream.Write(content);
            }
        }

        stream.Position = 0;
        return stream;
    }

    private static async Task AssertInvalidPdfAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Type.Should().Be(nameof(InvalidPartsPdfError));
    }

    private async Task AssertNothingStoredAsync(HttpClient client, ApiSet testSet)
    {
        factory.BlobMock.Verify(blob => blob.AddMusicPartContentAsync(It.Is<PartRelatedToSet>(relation => relation.SetId == testSet.Id), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Never);
        var set = await client.GetFromJsonAsync<ApiSet>($"sheetmusic/sets/{testSet.Id}/parts");
        set!.Parts.Should().BeEmpty();
        set.MissingParts.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task ChangePart_ShouldReplaceAssignmentAndPreserveRelationship_WhenReplacementPartIsSelected()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        var originalPartOnSet = await AddPartToSetAsync(testSet, parts[0]);
        var originalPdf = Encoding.UTF8.GetBytes("original PDF content");
        byte[]? replacementPdf = null;
        factory.BlobMock.Setup(blob => blob.GetMusicPartContentStreamAsync(
            It.Is<PartRelatedToSet>(relation => relation.SetId == testSet.Id && relation.PartId == parts[0].Id && relation.OrganizationId == TenantSeed.StavangerBrassBandOrganizationId),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(originalPdf));
        factory.BlobMock.Setup(blob => blob.AddMusicPartContentAsync(
                It.Is<PartRelatedToSet>(relation => relation.SetId == testSet.Id && relation.PartId == parts[1].Id && relation.OrganizationId == TenantSeed.StavangerBrassBandOrganizationId),
                It.IsAny<Stream>(),
                It.IsAny<CancellationToken>()))
            .Callback<PartRelatedToSet, Stream, CancellationToken>((_, content, _) => replacementPdf = ReadContent(content))
            .Returns(Task.CompletedTask);
        factory.BlobMock.Invocations.Clear();

        var response = await ChangePartAsync(adminClient, testSet.Id, parts[0].Id, parts[1].Id);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var changedPart = await response.Content.ReadFromJsonAsync<ApiSetPart>(JsonDefaults.Options);
        changedPart!.RelationshipId.Should().Be(originalPartOnSet!.RelationshipId);
        changedPart.MusicPartId.Should().Be(parts[1].Id);
        (await adminClient.GetAsync($"sheetmusic/sets/{testSet.Id}/parts/{parts[0].Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        replacementPdf.Should().Equal(originalPdf);
        factory.BlobMock.Verify(blob => blob.GetMusicPartContentStreamAsync(
            It.Is<PartRelatedToSet>(relation => relation.SetId == testSet.Id && relation.PartId == parts[0].Id),
            It.Is<CancellationToken>(token => token.CanBeCanceled)), Times.Once);
        factory.BlobMock.Verify(blob => blob.DeletePartContentAsync(
            It.Is<PartRelatedToSet>(relation => relation.SetId == testSet.Id && relation.PartId == parts[0].Id && relation.OrganizationId == TenantSeed.StavangerBrassBandOrganizationId)), Times.Once);
    }

    [Fact]
    public async Task ChangePart_ShouldReturnBadRequest_WhenReplacementPartIdentifierIsMissing()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var originalPartOnSet = await AddPartToSetAsync(testSet, part);

        var response = await adminClient.PutAsJsonAsync($"sheetmusic/sets/{testSet.Id}/parts/{part.Id}?api-version=2.0", new { });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var partOnSet = await adminClient.GetFromJsonAsync<ApiSetPart>($"sheetmusic/sets/{testSet.Id}/parts/{part.Id}");
        partOnSet!.RelationshipId.Should().Be(originalPartOnSet!.RelationshipId);
    }

    [Fact]
    public async Task ChangePart_ShouldReturnUnauthorized_WhenUnauthenticated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        await AddPartToSetAsync(testSet, parts[0]);

        var response = await ChangePartAsync(factory.CreateClient(), testSet.Id, parts[0].Id, parts[1].Id);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChangePart_ShouldReturnForbidden_WhenUserCannotManageMusic()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        await AddPartToSetAsync(testSet, parts[0]);

        var response = await ChangePartAsync(factory.CreateClientWithTestToken(TestUser.Testesen), testSet.Id, parts[0].Id, parts[1].Id);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChangePart_ShouldReturnConflict_WhenReplacementPartIsAlreadyAssigned()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        var originalPartOnSet = await AddPartToSetAsync(testSet, parts[0]);
        await AddPartToSetAsync(testSet, parts[1]);

        var response = await ChangePartAsync(adminClient, testSet.Id, parts[0].Id, parts[1].Id);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var partOnSet = await adminClient.GetFromJsonAsync<ApiSetPart>($"sheetmusic/sets/{testSet.Id}/parts/{parts[0].Id}");
        partOnSet!.RelationshipId.Should().Be(originalPartOnSet!.RelationshipId);
    }

    [Fact]
    public async Task ChangePart_ShouldReturnNotFound_WhenReplacementPartDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var originalPartOnSet = await AddPartToSetAsync(testSet, part);

        var response = await adminClient.PutAsJsonAsync($"sheetmusic/sets/{testSet.Id}/parts/{part.Id}?api-version=2.0", new { PartIdentifier = Guid.NewGuid() });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var partOnSet = await adminClient.GetFromJsonAsync<ApiSetPart>($"sheetmusic/sets/{testSet.Id}/parts/{part.Id}");
        partOnSet!.RelationshipId.Should().Be(originalPartOnSet!.RelationshipId);
    }

    [Fact]
    public async Task ChangePart_ShouldDeleteStagedReplacementPdf_WhenDatabaseSaveFails()
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseInMemoryDatabase($"ChangePartSaveFailure-{Guid.NewGuid()}")
            .Options;
        var organizationId = Guid.NewGuid();
        var set = new SheetMusicSet(1, "Test set") { OrganizationId = organizationId };
        var currentPart = new MusicPart { Id = Guid.NewGuid(), Name = "Current", Indexable = true, OrganizationId = organizationId };
        var replacementPart = new MusicPart { Id = Guid.NewGuid(), Name = "Replacement", Indexable = true, OrganizationId = organizationId };
        var assignment = new SheetMusicPart { Id = Guid.NewGuid(), SetId = set.Id, MusicPartId = currentPart.Id };

        await using var db = new FailingSaveChangesContext(options, TestTenant.For(organizationId));
        await db.AddRangeAsync(set, currentPart, replacementPart, assignment);
        await db.SaveChangesAsync();
        db.FailSaves = true;

        var mediator = new Mock<IMediator>();
        mediator.Setup(instance => instance.Send(It.IsAny<GetPartOnSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(assignment);
        mediator.Setup(instance => instance.Send(It.IsAny<SheetMusic.Api.Parts.Queries.GetMusicPart>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(replacementPart);
        var blobClient = new Mock<IBlobClient>();
        blobClient.Setup(instance => instance.GetMusicPartContentStreamAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(Encoding.UTF8.GetBytes("original PDF content")));
        blobClient.Setup(instance => instance.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var handler = new ChangePartOnSet.Handler(db, mediator.Object, blobClient.Object, TestAuditLog.For(db), NullLogger<ChangePartOnSet.Handler>.Instance);

        var action = () => handler.Handle(new ChangePartOnSet(set.Id.ToString(), currentPart.Id.ToString(), replacementPart.Id.ToString()), CancellationToken.None);

        await action.Should().ThrowAsync<InvalidOperationException>();
        blobClient.Verify(instance => instance.DeletePartContentAsync(
            It.Is<PartRelatedToSet>(relation => relation.SetId == set.Id && relation.PartId == replacementPart.Id && relation.OrganizationId == organizationId)), Times.Once);
        blobClient.Verify(instance => instance.DeletePartContentAsync(
            It.Is<PartRelatedToSet>(relation => relation.PartId == currentPart.Id)), Times.Never);
        assignment.MusicPartId.Should().Be(replacementPart.Id);

        await using var verificationDb = new SheetMusicContext(options, TestTenant.For(organizationId));
        var persistedAssignment = await verificationDb.SheetMusicParts.SingleAsync();
        persistedAssignment.MusicPartId.Should().Be(currentPart.Id);
    }

    [Fact]
    public async Task ChangePart_ShouldKeepBlobs_WhenSaveFailsAfterCommitting()
    {
        var blobClient = new Mock<IBlobClient>();
        var failure = new FailSave(afterCommit: true);

        var persistedPartId = await ChangePartWithFailingSaveAsync(failure, blobClient);

        persistedPartId.Should().Be(failure.ReplacementPartId!.Value);
        blobClient.Verify(instance => instance.DeletePartContentAsync(It.IsAny<PartRelatedToSet>()), Times.Never);
    }

    [Fact]
    public async Task ChangePart_ShouldKeepBlobsAndSurfaceSaveError_WhenReferenceCheckFails()
    {
        var blobClient = new Mock<IBlobClient>();

        // Disposing the context makes the reference check throw ObjectDisposedException.
        await ChangePartWithFailingSaveAsync(new FailSave(disposeContext: true), blobClient);

        blobClient.Verify(instance => instance.DeletePartContentAsync(It.IsAny<PartRelatedToSet>()), Times.Never);
    }

    [Fact]
    public async Task ChangePart_ShouldSurfaceSaveError_WhenDeletingReplacementBlobFails()
    {
        var blobClient = new Mock<IBlobClient>();
        blobClient.Setup(instance => instance.DeletePartContentAsync(It.IsAny<PartRelatedToSet>()))
            .ThrowsAsync(new IOException("Blob storage is unavailable"));
        var failure = new FailSave();

        await ChangePartWithFailingSaveAsync(failure, blobClient);

        blobClient.Verify(instance => instance.DeletePartContentAsync(
            It.Is<PartRelatedToSet>(relation => relation.PartId == failure.ReplacementPartId)), Times.Once);
    }

    /// <summary>Changes a part with a failing save, asserts that the save's error surfaces and returns the stored part ID.</summary>
    private static async Task<Guid> ChangePartWithFailingSaveAsync(FailSave failure, Mock<IBlobClient> blobClient)
    {
        var databaseName = $"ChangePartFailedSave-{Guid.NewGuid()}";
        var options = new DbContextOptionsBuilder<SheetMusicContext>().UseInMemoryDatabase(databaseName).Options;
        var organizationId = Guid.NewGuid();
        var set = new SheetMusicSet(1, "Test set") { OrganizationId = organizationId };
        var currentPart = new MusicPart { Id = Guid.NewGuid(), Name = "Current", Indexable = true, OrganizationId = organizationId };
        var replacementPart = new MusicPart { Id = Guid.NewGuid(), Name = "Replacement", Indexable = true, OrganizationId = organizationId };
        var assignment = new SheetMusicPart { Id = Guid.NewGuid(), SetId = set.Id, MusicPartId = currentPart.Id };

        await using var db = new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>(options).AddInterceptors(failure).Options,
            TestTenant.For(organizationId));
        await db.AddRangeAsync(set, currentPart, replacementPart, assignment);
        await db.SaveChangesAsync();
        failure.ReplacementPartId = replacementPart.Id;

        var mediator = new Mock<IMediator>();
        mediator.Setup(instance => instance.Send(It.IsAny<GetPartOnSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(assignment);
        mediator.Setup(instance => instance.Send(It.IsAny<SheetMusic.Api.Parts.Queries.GetMusicPart>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(replacementPart);
        blobClient.Setup(instance => instance.GetMusicPartContentStreamAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(Encoding.UTF8.GetBytes("original PDF content")));
        var handler = new ChangePartOnSet.Handler(db, mediator.Object, blobClient.Object, TestAuditLog.For(db), NullLogger<ChangePartOnSet.Handler>.Instance);

        var action = () => handler.Handle(new ChangePartOnSet(set.Id.ToString(), currentPart.Id.ToString(), replacementPart.Id.ToString()), CancellationToken.None);

        (await action.Should().ThrowAsync<TimeoutException>()).Which.Should().BeSameAs(failure.Error);

        await using var verificationDb = new SheetMusicContext(options, TestTenant.For(organizationId));
        return (await verificationDb.SheetMusicParts.SingleAsync()).MusicPartId;
    }

    /// <summary>Fails the save that assigns the replacement part, either before or after it is stored.</summary>
    private sealed class FailSave(bool afterCommit = false, bool disposeContext = false) : SaveChangesInterceptor
    {
        public TimeoutException Error { get; } = new("Simulated save failure");

        public Guid? ReplacementPartId { get; set; }

        private bool failing;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            failing = eventData.Context!.ChangeTracker.Entries<SheetMusicPart>().Any(entry => entry.Entity.MusicPartId == ReplacementPartId);
            if (!failing || afterCommit)
                return result;

            if (disposeContext)
                await eventData.Context.DisposeAsync();

            throw Error;
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default) =>
            failing ? throw Error : ValueTask.FromResult(result);
    }

    [Fact]
    public async Task ChangePart_ShouldCompleteChange_WhenCancelledAfterReplacementWriteStarts()
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseInMemoryDatabase($"ChangePartCancellation-{Guid.NewGuid()}")
            .Options;
        var organizationId = Guid.NewGuid();
        var set = new SheetMusicSet(1, "Test set") { OrganizationId = organizationId };
        var currentPart = new MusicPart { Id = Guid.NewGuid(), Name = "Current", Indexable = true, OrganizationId = organizationId };
        var replacementPart = new MusicPart { Id = Guid.NewGuid(), Name = "Replacement", Indexable = true, OrganizationId = organizationId };
        var assignment = new SheetMusicPart { Id = Guid.NewGuid(), SetId = set.Id, MusicPartId = currentPart.Id };

        await using var db = new SheetMusicContext(options, TestTenant.For(organizationId));
        await db.AddRangeAsync(set, currentPart, replacementPart, assignment);
        await db.SaveChangesAsync();

        var mediator = new Mock<IMediator>();
        mediator.Setup(instance => instance.Send(It.IsAny<GetPartOnSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(assignment);
        mediator.Setup(instance => instance.Send(It.IsAny<SheetMusic.Api.Parts.Queries.GetMusicPart>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(replacementPart);
        using var cancellation = new CancellationTokenSource();
        var blobClient = new Mock<IBlobClient>();
        blobClient.Setup(instance => instance.GetMusicPartContentStreamAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(Encoding.UTF8.GetBytes("original PDF content")));
        blobClient.Setup(instance => instance.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns((PartRelatedToSet _, Stream _, CancellationToken token) =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });
        var handler = new ChangePartOnSet.Handler(db, mediator.Object, blobClient.Object, TestAuditLog.For(db), NullLogger<ChangePartOnSet.Handler>.Instance);

        await handler.Handle(new ChangePartOnSet(set.Id.ToString(), currentPart.Id.ToString(), replacementPart.Id.ToString()), cancellation.Token);

        await using var verificationDb = new SheetMusicContext(options, TestTenant.For(organizationId));
        (await verificationDb.SheetMusicParts.SingleAsync()).MusicPartId.Should().Be(replacementPart.Id);
        blobClient.Verify(instance => instance.DeletePartContentAsync(
            It.Is<PartRelatedToSet>(relation => relation.PartId == replacementPart.Id)), Times.Never);
    }

    [Fact]
    public async Task ChangePart_ShouldSucceed_WhenOldBlobCleanupFailsAfterSave()
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseInMemoryDatabase($"ChangePartCleanupFailure-{Guid.NewGuid()}")
            .Options;
        var organizationId = Guid.NewGuid();
        var set = new SheetMusicSet(1, "Test set") { OrganizationId = organizationId };
        var currentPart = new MusicPart { Id = Guid.NewGuid(), Name = "Current", Indexable = true, OrganizationId = organizationId };
        var replacementPart = new MusicPart { Id = Guid.NewGuid(), Name = "Replacement", Indexable = true, OrganizationId = organizationId };
        var assignment = new SheetMusicPart { Id = Guid.NewGuid(), SetId = set.Id, MusicPartId = currentPart.Id };

        await using var db = new SheetMusicContext(options, TestTenant.For(organizationId));
        await db.AddRangeAsync(set, currentPart, replacementPart, assignment);
        await db.SaveChangesAsync();

        var mediator = new Mock<IMediator>();
        mediator.Setup(instance => instance.Send(It.IsAny<GetPartOnSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(assignment);
        mediator.Setup(instance => instance.Send(It.IsAny<SheetMusic.Api.Parts.Queries.GetMusicPart>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(replacementPart);
        var blobClient = new Mock<IBlobClient>();
        blobClient.Setup(instance => instance.GetMusicPartContentStreamAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(Encoding.UTF8.GetBytes("original PDF content")));
        blobClient.Setup(instance => instance.AddMusicPartContentAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        blobClient.Setup(instance => instance.DeletePartContentAsync(
                It.Is<PartRelatedToSet>(relation => relation.SetId == set.Id && relation.PartId == currentPart.Id)))
            .ThrowsAsync(new InvalidOperationException("Blob storage is unavailable"));
        var handler = new ChangePartOnSet.Handler(db, mediator.Object, blobClient.Object, TestAuditLog.For(db), NullLogger<ChangePartOnSet.Handler>.Instance);

        var action = () => handler.Handle(new ChangePartOnSet(set.Id.ToString(), currentPart.Id.ToString(), replacementPart.Id.ToString()), CancellationToken.None);

        await action.Should().NotThrowAsync();
        blobClient.Verify(instance => instance.DeletePartContentAsync(
            It.Is<PartRelatedToSet>(relation => relation.PartId == replacementPart.Id)), Times.Never);

        await using var verificationDb = new SheetMusicContext(options, TestTenant.For(organizationId));
        var persistedAssignment = await verificationDb.SheetMusicParts.SingleAsync();
        persistedAssignment.MusicPartId.Should().Be(replacementPart.Id);
    }
    [Fact]
    public async Task UploadPartsForSet_ShouldMarkUnknownZipEntryAsMissingPart_AndNotCreatePart()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var unknownPartName = $"unknown-part-{Guid.NewGuid():N}";

        using var memoryStream = new MemoryStream();
        using (var zip = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry($"{unknownPartName}.pdf");
            using var entryStream = entry.Open();
            await entryStream.WriteAsync(TestPdf.Create());
        }

        await memoryStream.FlushAsync();
        memoryStream.Position = 0;
        var uploadResponse = await FileUploader.UploadOneFileAndGetResponseFromStream(memoryStream, adminClient, $"sheetmusic/sets/{testSet.Id}");
        uploadResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var partResponse = await adminClient.GetAsync($"parts/{unknownPartName}");
        partResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var setResponse = await adminClient.GetAsync($"sheetmusic/sets/{testSet.Id}");
        setResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var set = await setResponse.Content.ReadFromJsonAsync<ApiSet>();
        set.Should().NotBeNull();
        set!.MissingParts.Should().NotBeNull();
        set.MissingParts.Should().Contain(unknownPartName);

        var setPartsResponse = await adminClient.GetAsync($"sheetmusic/sets/{testSet.Id}/parts");
        setPartsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var apiSet = await setPartsResponse.Content.ReadFromJsonAsync<ApiSet>();
        apiSet.Should().NotBeNull();
        apiSet!.Parts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("plain-text")]
    [InlineData("truncated")]
    [InlineData("corrupt-entry")]
    [InlineData("bad-checksum")]
    public async Task UploadPartsForSet_ShouldReturn400AndImportNothing_WhenZipIsUnreadable(string corruption)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();

        using var memoryStream = new MemoryStream(CreateUnreadableZip(corruption, parts));
        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(memoryStream, adminClient, $"sheetmusic/sets/{testSet.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(JsonDefaults.Options);
        problem!.Type.Should().Be("InvalidPartsZipError");

        var apiSet = await adminClient.GetFromJsonAsync<ApiSet>($"sheetmusic/sets/{testSet.Id}/parts", JsonDefaults.Options);
        apiSet!.Parts.Should().BeEmpty();
        factory.BlobMock.Verify(b => b.AddMusicPartContentAsync(It.Is<PartRelatedToSet>(r => r.SetId == testSet.Id), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // The first entry is always intact, so a partial import would show up as a part on the set.
    private static byte[] CreateUnreadableZip(string corruption, List<ApiPart> parts)
    {
        if (corruption == "empty")
            return [];
        if (corruption == "plain-text")
            return Encoding.UTF8.GetBytes("this is not a zip file");

        using var memoryStream = new MemoryStream();
        using (var zip = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
        {
            foreach (var part in parts)
            {
                using var entryStream = zip.CreateEntry($"{part.Name}.pdf", CompressionLevel.NoCompression).Open();
                entryStream.Write(Encoding.UTF8.GetBytes("content"));
            }
        }

        var bytes = memoryStream.ToArray();
        if (corruption == "truncated")
            return bytes[..(bytes.Length / 2)];
        if (corruption == "bad-checksum")
        {
            // Stored uncompressed, so the changed data still reads and only the checksum gives it away.
            bytes[bytes.AsSpan().LastIndexOf("content"u8)] = (byte)'C';
            return bytes;
        }

        // Give the last entry an unsupported compression method, in its central directory record.
        var header = bytes.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        bytes[header + 10] = 99;
        // .NET opens the entry using the method in the local header, so change that one too.
        var localHeader = bytes.AsSpan().LastIndexOf("PK\u0003\u0004"u8);
        bytes[localHeader + 8] = 99;
        return bytes;
    }

    [Fact]
    public async Task UploadPartsForSet_ShouldCreateCorrectPartsOnSet()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient)
            .ProvisionSingleSetAsync();

        var partCount = 30;
        var parts = await new PartDataBuilder(adminClient)
            .WithParts(partCount)
            .ProvisionAsync();

        await UploadPartsAsync(parts, testSet);

        var partsResponse = await adminClient.GetAsync($"sheetmusic/sets/{testSet.Id}/parts");
        partsResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await partsResponse.Content.ReadAsStringAsync();
        Debug.Write(body);

        var set = JsonSerializer.Deserialize<ApiSet>(body, JsonDefaults.Options);
        set.Should().NotBeNull();
        set?.Parts.Should().NotBeEmpty();
        set?.Parts?.Count.Should().Be(partCount);

        foreach (var setPart in set?.Parts ?? [])
        {
            setPart.SetId.Should().Be(testSet.Id);
            parts.Should().Contain(p => p.Id == setPart.MusicPartId);
        }
    }

    [Fact]
    public async Task GetPartsAsZip_ShouldGiveCorrectContent()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var testSet = await new SetDataBuilder(adminClient)
            .ProvisionSingleSetAsync();

        var partCount = 30;
        var parts = await new PartDataBuilder(adminClient)
            .WithParts(partCount)
            .ProvisionAsync();

        await UploadPartsAsync(parts, testSet);
        factory.BlobMock.Setup(bm => bm.GetMusicPartContentStreamAsync(It.IsAny<PartRelatedToSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream());

        var token = await GetDownloadTokenAsync(testSet);
        var zipResponse = await adminClient.GetAsync($"sheetmusic/sets/{testSet.Id}/zip?downloadToken={token}");
        zipResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var memoryStream = await zipResponse.Content.ReadAsStreamAsync();
        using var zip = new ZipArchive(memoryStream);
        zip.Entries.Count.Should().Be(partCount);

        foreach (var entry in zip.Entries)
        {
            parts.Should().Contain(s => $"{s.Name}.pdf" == entry.Name);
        }
    }

    private static MemoryStream CreatePdf(int pageCount)
    {
        using var document = new PdfDocument();
        for (var page = 0; page < pageCount; page++)
            document.AddPage();

        var content = new MemoryStream();
        document.Save(content, false);
        content.Position = 0;
        return content;
    }

    private async Task<ApiSetPart?> AddPartToSetAsync(ApiSet set, ApiPart part)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        await FileUploader.UploadOneFile($"{part.Name}.pdf", TestPdf.Create(), adminClient, $"sheetmusic/sets/{set.Id}/parts/{part.Name}/content?api-version=2.0");

        factory.BlobMock.Verify(b =>
            b.AddMusicPartContentAsync(It.Is<PartRelatedToSet>(r => r.SetId == set.Id && r.PartId == part.Id), It.IsAny<Stream>(), It.IsAny<CancellationToken>()),
            Times.Once);

        var response = await adminClient.GetAsync($"sheetmusic/sets/{set.Id}/parts/{part.Id}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var setPart = await response.Content.ReadFromJsonAsync<ApiSetPart>(JsonDefaults.Options);

        return setPart;
    }

    private static Task<HttpResponseMessage> ChangePartAsync(HttpClient client, Guid setId, Guid currentPartId, Guid replacementPartId)
    {
        return client.PutAsJsonAsync($"sheetmusic/sets/{setId}/parts/{currentPartId}?api-version=2.0", new { PartIdentifier = replacementPartId });
    }

    private static byte[] ReadContent(Stream content)
    {
        using var copy = new MemoryStream();
        content.CopyTo(copy);
        return copy.ToArray();
    }

    private sealed class FailingSaveChangesContext(DbContextOptions<SheetMusicContext> options, SheetMusic.Api.Users.Authorization.ITenantContext tenantContext) : SheetMusicContext(options, tenantContext)
    {
        public bool FailSaves { get; set; }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (FailSaves)
                throw new InvalidOperationException("Database save failed");

            return base.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<string> GetDownloadTokenAsync(ApiSet set)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var tokenResponse = await adminClient.GetAsync($"sheetmusic/sets/{set.Id}/zip/token");
        var body = await tokenResponse.Content.ReadAsStringAsync();

        return body.Trim('"');
    }

    private async Task UploadPartsAsync(List<ApiPart> parts, ApiSet set)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var content = TestPdf.Create();

        using var memoryStream = new MemoryStream();
        using (var zip = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
        {
            foreach (var part in parts)
            {
                var entry = zip.CreateEntry($"{part.Name}.pdf");
                using var entryStream = entry.Open();
                await entryStream.WriteAsync(content);
                await entryStream.FlushAsync();
            }
        }

        await memoryStream.FlushAsync();
        await FileUploader.UploadFromStream(memoryStream, adminClient, $"sheetmusic/sets/{set.Id}");
    }

    [Fact]
    public async Task AddNewSet_ShouldBeForbidden_WhenMusikant()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.PostAsJsonAsync("sheetmusic/sets", new { Title = "Test Set", Composer = "Test" });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AddNewSet_ShouldBeSuccessful_WhenNoteansvarlig()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Noteansvarlig);

        var response = await client.PostAsJsonAsync("sheetmusic/sets", new { Title = $"Noteansvarlig Set {Guid.NewGuid()}", Composer = "Test" });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetSet_ShouldReturn404_WhenNotFound()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.GetAsync("sheetmusic/sets/nonexistent-set-xyz");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task UpdateSet_ShouldReturn404_WhenSetDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PutAsJsonAsync("sheetmusic/sets/nonexistent-set-xyz", new { Title = "Test", Composer = "Test" });
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetPartsForSet_ShouldReturn404_WhenSetDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.GetAsync("sheetmusic/sets/nonexistent-set-xyz/parts");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("?downloadToken=invalid-token", true)]
    [InlineData("", false)]
    [InlineData("?downloadToken=invalid-token", false)]
    public async Task GetSinglePartFile_ShouldReturnBadRequestProblemDetails_WhenTokenIsMissingOrInvalid(string query, bool signedIn)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await AddPartToSetAsync(testSet, part);
        var client = signedIn ? adminClient : factory.CreateClient();

        var response = await client.GetAsync($"sheetmusic/sets/{testSet.Title}/parts/{part.Name}/pdf{query}");

        await AssertInvalidDownloadTokenAsync(response);
    }

    private static async Task AssertInvalidDownloadTokenAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Detail.Should().Be("Download token must be provided and valid");
    }

    [Fact]
    public async Task GetDownloadToken_ShouldReturn404_WhenSetDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.GetAsync("sheetmusic/sets/nonexistent-set-xyz/zip/token");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("?downloadToken=invalid", true)]
    [InlineData("", false)]
    [InlineData("?downloadToken=invalid", false)]
    public async Task GetPartsAsZip_ShouldReturnBadRequestProblemDetails_WhenTokenIsMissingOrInvalid(string query, bool signedIn)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var client = signedIn ? adminClient : factory.CreateClient();

        var response = await client.GetAsync($"sheetmusic/sets/{testSet.Id}/zip{query}");

        await AssertInvalidDownloadTokenAsync(response);
    }

    [Fact]
    public async Task GetPartsAsZip_ShouldReturn404_WhenSetDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.GetAsync("sheetmusic/sets/nonexistent-set-xyz/zip?downloadToken=irrelevant");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetSetsThatHasPartsButNoFiles_ShouldBeSuccessful()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.GetAsync("sheetmusic/sets/withoutFiles");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetSetsThatHasPartsButNoFiles_ShouldPassRequestCancellationToStorage()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        (await FileUploader.UploadOneFile($"{part.Name}.pdf", TestPdf.Create(), adminClient, $"sheetmusic/sets/{testSet.Id}/parts/{part.Name}/content?api-version=2.0")).Should().BeTrue();

        var response = await adminClient.GetAsync("sheetmusic/sets/withoutFiles");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        factory.BlobMock.Verify(b => b.HasPdfFileAsync(
            It.Is<PartRelatedToSet>(identifier => identifier.SetId == testSet.Id),
            It.Is<CancellationToken>(token => token.CanBeCanceled)));
    }

    [Fact]
    public async Task DeleteSet_ShouldBeForbidden_WhenMusikant()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        var response = await client.DeleteAsync($"sheetmusic/sets/{testSet.ArchiveNumber}");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task DeleteSet_ShouldBeSuccessful_WhenNoteansvarlig()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var testSet = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        var client = factory.CreateClientWithTestToken(TestUser.Noteansvarlig);
        var response = await client.DeleteAsync($"sheetmusic/sets/{testSet.ArchiveNumber}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
