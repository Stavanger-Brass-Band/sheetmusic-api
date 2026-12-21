using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Test.Utility;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;
using BlobClient = SheetMusic.Api.BlobStorage.BlobClient;

namespace SheetMusic.Api.Test.Sets;

/// <summary>
/// Runs the part download endpoint against the real <see cref="BlobClient"/> on Azurite, since the
/// <see cref="SheetMusicWebAppFactory"/> blob mock cannot reproduce how storage reports a missing file.
/// </summary>
[Collection(Collections.Azurite)]
public class PartDownloadAzuriteTests(AzuriteFixture azurite)
{
    [Fact]
    public async Task GetSinglePartFile_ShouldReturnNotFoundProblemDetails_WhenFileIsMissingAtBothBlobPaths()
    {
        var containerName = $"sheet-music-{Guid.NewGuid():N}";
        var blobServiceClient = azurite.CreateClientFromConnectionString();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["BlobStorage:ContainerName"] = containerName })
            .Build();
        using var factory = new SheetMusicWebAppFactory().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.TryRemoveService<IBlobClient>();
            services.AddSingleton<IBlobClient>(new BlobClient(blobServiceClient, configuration, NullLogger<BlobClient>.Instance));
        }));
        var adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(TestUser.Administrator));
        var set = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var path = Path.Combine(Path.GetTempPath(), $"{part.Name}.pdf");
        await File.WriteAllTextAsync(path, "pdf content");
        (await FileUploader.UploadOneFile(path, adminClient, $"sheetmusic/sets/{set.Id}/parts/{part.Name}/content?api-version=2.0")).Should().BeTrue();
        var identifier = new PartRelatedToSet(set.Id, part.Id, TenantSeed.StavangerBrassBandOrganizationId);
        var container = blobServiceClient.GetBlobContainerClient(containerName);
        (await container.DeleteBlobAsync(identifier.BlobPath)).IsError.Should().BeFalse();
        (await container.DeleteBlobAsync(identifier.LegacyBlobPath)).IsError.Should().BeFalse();
        var token = (await adminClient.GetStringAsync($"sheetmusic/sets/{set.Id}/zip/token")).Trim('"');

        var response = await factory.CreateClient().GetAsync($"sheetmusic/sets/{set.Id}/parts/{part.Id}/pdf?downloadToken={token}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Status.Should().Be(404);
        problem.Type.Should().Be("NotFoundError");
    }
}
