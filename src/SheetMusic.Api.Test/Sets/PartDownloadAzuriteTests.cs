using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Parts.ViewModels;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Test.Utility;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;
using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using BlobClient = SheetMusic.Api.BlobStorage.BlobClient;

namespace SheetMusic.Api.Test.Sets;

/// <summary>
/// Runs the part download endpoints against the real <see cref="BlobClient"/> on Azurite, since the
/// <see cref="SheetMusicWebAppFactory"/> blob mock cannot reproduce how storage reports a missing file.
/// </summary>
[Collection(Collections.Azurite)]
public class PartDownloadAzuriteTests(AzuriteFixture azurite)
{
    private static readonly byte[] PartFile = TestPdf.Create();
    private readonly string containerName = $"sheet-music-{Guid.NewGuid():N}";
    private readonly BlobServiceClient blobServiceClient = azurite.CreateClientFromConnectionString();

    [Fact]
    public async Task GetSinglePartFile_ShouldReturnNotFoundProblemDetails_WhenFileIsMissingAtBothBlobPaths()
    {
        using var factory = CreateFactory();
        var adminClient = CreateAdminClient(factory);
        var set = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await UploadPartFileAsync(adminClient, set.Id, part);
        await DeletePartFileAtBothPathsAsync(set.Id, part.Id);
        var token = await GetDownloadTokenAsync(adminClient, set.Id);

        var response = await factory.CreateClient().GetAsync($"sheetmusic/sets/{set.Id}/parts/{part.Id}/pdf?downloadToken={token}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Status.Should().Be(404);
        problem.Type.Should().Be("NotFoundError");
    }

    [Fact]
    public async Task GetZip_ShouldLeaveOutPart_WhenItsFileIsMissingAtBothBlobPaths()
    {
        using var factory = CreateFactory();
        var adminClient = CreateAdminClient(factory);
        var set = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        var (present, missing) = (parts[0], parts[1]);
        await UploadPartFileAsync(adminClient, set.Id, present);
        await UploadPartFileAsync(adminClient, set.Id, missing);
        await DeletePartFileAtBothPathsAsync(set.Id, missing.Id);
        var token = await GetDownloadTokenAsync(adminClient, set.Id);

        var response = await factory.CreateClient().GetAsync($"sheetmusic/sets/{set.Id}/zip?downloadToken={token}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);
        zip.Entries.Select(entry => entry.Name).Should().BeEquivalentTo([$"{present.Name}.pdf"]);
        await using var entryStream = zip.Entries.Single().Open();
        using var downloaded = new MemoryStream();
        await entryStream.CopyToAsync(downloaded);
        downloaded.ToArray().Should().Equal(PartFile);
    }

    [Fact]
    public async Task GetZip_ShouldReturnNotFoundAsJson_WhenNoPartHasAFile()
    {
        using var factory = CreateFactory();
        var adminClient = CreateAdminClient(factory);
        var set = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await UploadPartFileAsync(adminClient, set.Id, part);
        await DeletePartFileAtBothPathsAsync(set.Id, part.Id);
        var token = await GetDownloadTokenAsync(adminClient, set.Id);

        var response = await factory.CreateClient().GetAsync($"sheetmusic/sets/{set.Id}/zip?downloadToken={token}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
    }

    // Failing only GET lets the property lookup that opens a stream succeed, so the failure happens mid-read.
    [Theory]
    [InlineData("parts/{0}/pdf", null)]
    [InlineData("zip", null)]
    [InlineData("zip", "GET")]
    public async Task Download_ShouldReturnFailedDependency_WhenStorageFails(string path, string? failingMethod)
    {
        var storage = new FailingStoragePolicy();
        var options = new BlobClientOptions();
        options.AddPolicy(storage, HttpPipelinePosition.PerCall);
        using var factory = CreateFactory(azurite.CreateClientFromConnectionString(options));
        var adminClient = CreateAdminClient(factory);
        var set = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await UploadPartFileAsync(adminClient, set.Id, part);
        var token = await GetDownloadTokenAsync(adminClient, set.Id);
        storage.Fails = request => failingMethod is null || request.Method.Method == failingMethod;

        var response = await factory.CreateClient().GetAsync($"sheetmusic/sets/{set.Id}/{string.Format(path, part.Id)}?downloadToken={token}");

        response.StatusCode.Should().Be(HttpStatusCode.FailedDependency);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Type.Should().Be("BlobInteractionError");
    }

    [Fact]
    public async Task ChangePart_ShouldReturnFailedDependencyAndKeepAssignment_WhenReadingCurrentFileFails()
    {
        var storage = new FailingStoragePolicy();
        var options = new BlobClientOptions();
        options.AddPolicy(storage, HttpPipelinePosition.PerCall);
        using var factory = CreateFactory(azurite.CreateClientFromConnectionString(options));
        var adminClient = CreateAdminClient(factory);
        var set = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        await UploadPartFileAsync(adminClient, set.Id, parts[0]);
        storage.Fails = request => request.Method.Method == "GET";

        var response = await adminClient.PutAsJsonAsync($"sheetmusic/sets/{set.Id}/parts/{parts[0].Id}?api-version=2.0", new { PartIdentifier = parts[1].Id });

        response.StatusCode.Should().Be(HttpStatusCode.FailedDependency);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Type.Should().Be("BlobInteractionError");
        (await adminClient.GetAsync($"sheetmusic/sets/{set.Id}/parts/{parts[0].Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await adminClient.GetAsync($"sheetmusic/sets/{set.Id}/parts/{parts[1].Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetSetsWithoutFiles_ShouldReturnFailedDependency_WhenStorageFails(bool failOnlyLegacyPath)
    {
        var storage = new FailingStoragePolicy();
        var options = new BlobClientOptions();
        options.AddPolicy(storage, HttpPipelinePosition.PerCall);
        using var factory = CreateFactory(azurite.CreateClientFromConnectionString(options));
        var adminClient = CreateAdminClient(factory);
        var set = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await UploadPartFileAsync(adminClient, set.Id, part);
        await DeletePartFileAtBothPathsAsync(set.Id, part.Id);
        var legacyPath = new PartRelatedToSet(set.Id, part.Id, TenantSeed.StavangerBrassBandOrganizationId).LegacyBlobPath;
        storage.Fails = request => !failOnlyLegacyPath
            || Uri.UnescapeDataString(request.Uri.Path).EndsWith($"{containerName}/{legacyPath}");

        var response = await adminClient.GetAsync("sheetmusic/sets/withoutFiles");

        response.StatusCode.Should().Be(HttpStatusCode.FailedDependency);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Type.Should().Be("BlobInteractionError");
    }

    private sealed class FailingStoragePolicy : HttpPipelineSynchronousPolicy
    {
        public Func<Request, bool> Fails { get; set; } = _ => false;

        public override void OnSendingRequest(HttpMessage message)
        {
            if (Fails(message.Request))
                throw new RequestFailedException(503, "Storage is unavailable");
        }
    }

    private WebApplicationFactory<Program> CreateFactory(BlobServiceClient? serviceClient = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["BlobStorage:ContainerName"] = containerName })
            .Build();
        return new SheetMusicWebAppFactory().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.TryRemoveService<IBlobClient>();
            services.AddSingleton<IBlobClient>(new BlobClient(serviceClient ?? blobServiceClient, configuration, NullLogger<BlobClient>.Instance));
        }));
    }

    private static HttpClient CreateAdminClient(WebApplicationFactory<Program> factory)
    {
        var adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(TestUser.Administrator));
        return adminClient;
    }

    private static async Task UploadPartFileAsync(HttpClient adminClient, Guid setId, ApiPart part)
    {
        (await FileUploader.UploadOneFile($"{part.Name}.pdf", PartFile, adminClient, $"sheetmusic/sets/{setId}/parts/{part.Name}/content?api-version=2.0")).Should().BeTrue();
    }

    private async Task DeletePartFileAtBothPathsAsync(Guid setId, Guid partId)
    {
        var identifier = new PartRelatedToSet(setId, partId, TenantSeed.StavangerBrassBandOrganizationId);
        var container = blobServiceClient.GetBlobContainerClient(containerName);
        (await container.DeleteBlobAsync(identifier.BlobPath)).IsError.Should().BeFalse();
        (await container.DeleteBlobAsync(identifier.LegacyBlobPath)).IsError.Should().BeFalse();
    }

    private static async Task<string> GetDownloadTokenAsync(HttpClient adminClient, Guid setId) =>
        (await adminClient.GetStringAsync($"sheetmusic/sets/{setId}/zip/token")).Trim('"');
}