using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.BlobStorage;

/// <summary>
/// Reads and writes sheet music PDFs in blob storage via an injected <see cref="BlobServiceClient"/>.
/// The client is resolved through the Aspire Azure Storage Blobs integration (see Program.cs), which
/// transparently handles both a local emulator connection string and, once published, a service
/// endpoint URI combined with a managed identity credential - so this class never needs to know which
/// case it is running under.
/// </summary>
public class BlobClient(BlobServiceClient blobServiceClient, IConfiguration configuration, ILogger<BlobClient> logger) : IBlobClient
{
    private readonly string containerName = GetContainerName(configuration);

    internal static string GetContainerName(IConfiguration configuration) =>
        configuration["BlobStorage:ContainerName"] ?? "sheet-music";
    private readonly SemaphoreSlim containerInitializationLock = new(1, 1);
    private bool containerInitialized;

    private BlobContainerClient GetContainer()
    {
        return blobServiceClient.GetBlobContainerClient(containerName);
    }

    public async Task EnsureContainerExistsAsync()
    {
        await EnsureContainerExistsAsync(CancellationToken.None);
    }

    public async Task<byte[]> GetMusicPartContentAsync(PartRelatedToSet identifier, CancellationToken cancellationToken = default)
    {
        var content = await ReadWithLegacyFallbackAsync(identifier, blob => blob.DownloadContentAsync(cancellationToken), cancellationToken);
        return content.Value.Content.ToArray();
    }

    public async Task<Stream> GetMusicPartContentStreamAsync(PartRelatedToSet identifier, CancellationToken cancellationToken = default)
    {
        var content = await ReadWithLegacyFallbackAsync(identifier, blob => blob.OpenReadAsync(cancellationToken: cancellationToken), cancellationToken);
        return new PartFileReadStream(content);
    }

    private async Task<T> ReadWithLegacyFallbackAsync<T>(PartRelatedToSet identifier, Func<Azure.Storage.Blobs.BlobClient, Task<T>> read, CancellationToken cancellationToken)
    {
        RequestFailedException? primaryError = null;
        try
        {
            try
            {
                return await read(GetBlob(identifier));
            }
            catch (RequestFailedException error) when (error.Status == 404 && identifier.HasLegacyFallback)
            {
                primaryError = error;
                cancellationToken.ThrowIfCancellationRequested();
                var result = await read(GetContainer().GetBlobClient(identifier.LegacyBlobPath));
                LogLegacyFallback(identifier);
                return result;
            }
        }
        catch (RequestFailedException error) when (error.Status == 404)
        {
            // NotFoundError carries no inner exception and the ProblemDetails body must not expose storage details,
            // so the storage error is logged here before it is translated.
            var triedPaths = identifier.HasLegacyFallback
                ? $"{identifier.BlobPath}, {identifier.LegacyBlobPath}"
                : identifier.BlobPath;
            logger.LogWarning(
                error,
                "Note blob for set {SetId}, part {PartId} was not found in container {ContainerName} at {TriedBlobPaths}; storage returned {Status} {ErrorCode} (primary path: {PrimaryStatus} {PrimaryErrorCode} {PrimaryMessage})",
                identifier.SetId, identifier.PartId, containerName, triedPaths, error.Status, error.ErrorCode,
                primaryError?.Status, primaryError?.ErrorCode, primaryError?.Message);
            throw new NotFoundError($"sets/{identifier.SetId}/parts/{identifier.PartId}", "Part file was not found");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BlobInteractionError("Error occurred when reading part file", ex);
        }
    }

    private void LogLegacyFallback(PartRelatedToSet identifier) =>
        logger.LogWarning(
            "Note blob served from legacy path {LegacyBlobPath} because {BlobPath} does not exist (set {SetId}, part {PartId}); run the note blob copy job (#510)",
            identifier.LegacyBlobPath, identifier.BlobPath, identifier.SetId, identifier.PartId);
    public async Task AddMusicPartContentAsync(PartRelatedToSet identifier, Stream contentStream, CancellationToken cancellationToken)
    {
        using var bufferedContent = contentStream.CanSeek ? null : new MemoryStream();
        Stream uploadContent = contentStream;
        try
        {
            if (bufferedContent is not null)
            {
                await contentStream.CopyToAsync(bufferedContent, cancellationToken);
                bufferedContent.Position = 0;
                uploadContent = bufferedContent;
            }

            var initialPosition = uploadContent.Position;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    await EnsureContainerExistsAsync(cancellationToken);
                    await UploadAsync(identifier, uploadContent, cancellationToken);
                    return;
                }
                catch (RequestFailedException error) when (error.Status == 404 && attempt == 0)
                {
                    // Azurite can be recreated while the local API process remains alive, invalidating the cached container state.
                    Volatile.Write(ref containerInitialized, false);
                    uploadContent.Position = initialPosition;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BlobInteractionError("Error occured when uploading from stream", ex);
        }
    }

    private Azure.Storage.Blobs.BlobClient GetBlob(PartRelatedToSet identifier)
    {
        var container = GetContainer();
        return container.GetBlobClient(identifier.BlobPath);
    }

    /// <summary>
    /// Writes the organization path and, while the legacy fallback exists, the legacy path too (dual-write), so that
    /// rolling back to a release that only reads <c>{setId}/{partId}.pdf</c> still finds every upload. Removed in #515.
    /// </summary>
    private async Task UploadAsync(PartRelatedToSet identifier, Stream contentStream, CancellationToken cancellationToken)
    {
        var initialPosition = contentStream.Position;
        await GetBlob(identifier).UploadAsync(contentStream, overwrite: true, cancellationToken: cancellationToken);
        if (!identifier.HasLegacyFallback)
            return;

        contentStream.Position = initialPosition;
        await GetContainer().GetBlobClient(identifier.LegacyBlobPath).UploadAsync(contentStream, overwrite: true, cancellationToken: cancellationToken);
    }

    private async Task EnsureContainerExistsAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref containerInitialized))
            return;

        await containerInitializationLock.WaitAsync(cancellationToken);
        try
        {
            if (!Volatile.Read(ref containerInitialized))
            {
                await GetContainer().CreateIfNotExistsAsync(cancellationToken: cancellationToken);
                Volatile.Write(ref containerInitialized, true);
            }
        }
        finally
        {
            containerInitializationLock.Release();
        }
    }

    public async Task DeleteSetContentAsync(Guid setId, Guid? organizationId)
    {
        var container = GetContainer();
        var prefixes = organizationId is { } organization
            ? new[] { $"{organization}/{setId}/", $"{setId}/" }
            : new[] { $"{setId}/" };

        foreach (var prefix in prefixes)
            await DeleteByPrefixAsync(container, prefix);
    }

    public Task DeleteOrganizationContentAsync(Guid organizationId) =>
        DeleteByPrefixAsync(GetContainer(), $"{organizationId}/");

    private static async Task DeleteByPrefixAsync(BlobContainerClient container, string prefix)
    {
        await foreach (var blobItem in container.GetBlobsAsync(new GetBlobsOptions { Prefix = prefix }))
        {
            await container.DeleteBlobIfExistsAsync(blobItem.Name);
        }
    }

    public async Task<bool> HasPdfFileAsync(PartRelatedToSet identifier, CancellationToken cancellationToken = default)
    {
        try
        {
            var length = await GetContentLengthAsync(GetBlob(identifier), cancellationToken);
            if (length is null && identifier.HasLegacyFallback)
            {
                length = await GetContentLengthAsync(GetContainer().GetBlobClient(identifier.LegacyBlobPath), cancellationToken);
                if (length is not null)
                    LogLegacyFallback(identifier);
            }

            return length > 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BlobInteractionError("Error occurred when checking for part file", ex);
        }
    }

    private static async Task<long?> GetContentLengthAsync(Azure.Storage.Blobs.BlobClient blob, CancellationToken cancellationToken)
    {
        try
        {
            var properties = await blob.GetPropertiesAsync(cancellationToken: cancellationToken);
            return properties.Value.ContentLength;
        }
        catch (RequestFailedException error) when (error.Status == 404)
        {
            return null;
        }
    }

    public async Task DeletePartContentAsync(PartRelatedToSet identifier)
    {
        await GetBlob(identifier).DeleteIfExistsAsync();
        if (identifier.HasLegacyFallback)
            await GetContainer().GetBlobClient(identifier.LegacyBlobPath).DeleteIfExistsAsync();
    }
    public Task AddProfilePictureAsync(string blobName, Stream contentStream, CancellationToken cancellationToken) =>
        AddImageAsync(blobName, contentStream, "profile picture", cancellationToken);

    public Task<Stream> GetProfilePictureAsync(string blobName, CancellationToken cancellationToken) =>
        GetImageAsync(blobName, "Profile picture", cancellationToken);

    public Task DeleteProfilePictureAsync(string blobName, CancellationToken cancellationToken) =>
        DeleteImageAsync(blobName, "profile picture", cancellationToken);

    public Task AddOrganizationLogoAsync(string blobName, Stream contentStream, CancellationToken cancellationToken) =>
        AddImageAsync(blobName, contentStream, "organization logo", cancellationToken);

    public Task<Stream> GetOrganizationLogoAsync(string blobName, CancellationToken cancellationToken) =>
        GetImageAsync(blobName, "Organization logo", cancellationToken);

    public Task DeleteOrganizationLogoAsync(string blobName, CancellationToken cancellationToken) =>
        DeleteImageAsync(blobName, "organization logo", cancellationToken);

    private async Task AddImageAsync(string blobName, Stream contentStream, string description, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureContainerExistsAsync(cancellationToken);
            await GetContainer().GetBlobClient(blobName).UploadAsync(contentStream, overwrite: false, cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BlobInteractionError($"Error occurred when uploading {description}", ex);
        }
    }

    private async Task<Stream> GetImageAsync(string blobName, string description, CancellationToken cancellationToken)
    {
        try
        {
            return await GetContainer().GetBlobClient(blobName).OpenReadAsync(cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            throw new FileNotFoundException($"{description} blob was not found", blobName, ex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BlobInteractionError($"Error occurred when reading {description.ToLowerInvariant()}", ex);
        }
    }

    private async Task DeleteImageAsync(string blobName, string description, CancellationToken cancellationToken)
    {
        try
        {
            await GetContainer().GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BlobInteractionError($"Error occurred when deleting {description}", ex);
        }
    }
}