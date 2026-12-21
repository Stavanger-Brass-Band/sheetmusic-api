using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Sets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.BlobStorage;

public sealed record NoteBlobCopyReport(int Copied, int Skipped, int Failed);

/// <summary>
/// Copies note PDFs from the legacy <c>{setId}/{partId}.pdf</c> layout to <c>{organizationId}/{setId}/{partId}.pdf</c>
/// (#510). Idempotent: a target that already exists is never overwritten (it may hold a newer upload). Each copy is
/// verified by downloading the target again and comparing its size and MD5 with the source, and a copy whose source
/// was deleted meanwhile is removed again. Legacy blobs are left in place; they are removed one release later (#515).
/// </summary>
public sealed class NoteBlobCopyJob(BlobServiceClient blobServiceClient, IConfiguration configuration, SheetMusicContext db, ILogger<NoteBlobCopyJob> logger)
{
    public const string CommandLineSwitch = "--copy-note-blobs";

    public async Task<NoteBlobCopyReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var container = blobServiceClient.GetBlobContainerClient(BlobClient.GetContainerName(configuration));
        if (!await container.ExistsAsync(cancellationToken))
        {
            logger.LogWarning("Container {Container} does not exist; nothing to copy", container.Name);
            return new NoteBlobCopyReport(0, 0, 0);
        }

        // Background job without a tenant that copies every organization's blobs: IgnoreQueryFilters is
        // allowlisted here (#498, see SheetMusicContext).
        var organizationBySet = await db.SheetMusicSets
            .IgnoreQueryFilters()
            .AsNoTracking()
            .ToDictionaryAsync(set => set.Id, set => set.OrganizationId, cancellationToken);

        int copied = 0, skipped = 0, failed = 0;
        await foreach (var item in container.GetBlobsAsync(cancellationToken: cancellationToken))
        {
            if (!TryParseLegacyPath(item.Name, out var setId, out var partId))
                continue;

            if (!organizationBySet.TryGetValue(setId, out var organizationId))
            {
                logger.LogWarning("Skipping {Blob}: set {SetId} is missing", item.Name, setId);
                skipped++;
                continue;
            }

            var outcome = await CopyAsync(container, new PartRelatedToSet(setId, partId, organizationId), cancellationToken);
            switch (outcome)
            {
                case Outcome.Copied: copied++; break;
                case Outcome.Skipped: skipped++; break;
                default: failed++; break;
            }
        }

        var report = new NoteBlobCopyReport(copied, skipped, failed);
        logger.LogInformation("Note blob copy finished: {Copied} copied, {Skipped} skipped, {Failed} failed", report.Copied, report.Skipped, report.Failed);
        return report;
    }

    private enum Outcome { Copied, Skipped, Failed }

    private async Task<Outcome> CopyAsync(BlobContainerClient container, PartRelatedToSet identifier, CancellationToken cancellationToken)
    {
        var source = container.GetBlobClient(identifier.LegacyBlobPath);
        var target = container.GetBlobClient(identifier.BlobPath);
        try
        {
            if (await target.ExistsAsync(cancellationToken))
            {
                var sourceProperties = (await source.GetPropertiesAsync(cancellationToken: cancellationToken)).Value;
                var targetProperties = (await target.GetPropertiesAsync(cancellationToken: cancellationToken)).Value;
                var hashesDiffer = sourceProperties.ContentHash is { Length: > 0 } && targetProperties.ContentHash is { Length: > 0 }
                    && !HashesEqual(sourceProperties.ContentHash, targetProperties.ContentHash);
                if (sourceProperties.ContentLength != targetProperties.ContentLength || hashesDiffer)
                    logger.LogWarning("Skipping {Source}: {Target} already exists with different content (newer upload?); left untouched", source.Name, target.Name);
                return Outcome.Skipped;
            }

            var download = (await source.DownloadContentAsync(cancellationToken)).Value;
            var content = download.Content.ToArray();
            var md5 = MD5.HashData(content);
            if (download.Details.ContentHash is { Length: > 0 } storedHash && !storedHash.AsSpan().SequenceEqual(md5))
            {
                logger.LogError("Failed {Source}: downloaded content does not match the stored MD5", source.Name);
                return Outcome.Failed;
            }

            Response<BlobContentInfo> upload;
            try
            {
                upload = await target.UploadAsync(BinaryData.FromBytes(content), new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = download.Details.ContentType ?? "application/pdf", ContentHash = md5 },
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                }, cancellationToken);
            }
            catch (RequestFailedException error) when (error.Status == 409)
            {
                logger.LogInformation("Skipping {Source}: {Target} was created concurrently", source.Name, target.Name);
                return Outcome.Skipped;
            }

            var verified = (await target.DownloadContentAsync(new BlobDownloadOptions
            {
                Conditions = new BlobRequestConditions { IfMatch = upload.Value.ETag },
            }, cancellationToken)).Value.Content.ToArray();
            if (verified.LongLength != content.LongLength || !HashesEqual(MD5.HashData(verified), md5))
            {
                logger.LogError("Failed {Source}: verification of {Target} failed; removing the copy so a re-run retries it", source.Name, target.Name);
                await target.DeleteIfExistsAsync(conditions: new BlobRequestConditions { IfMatch = upload.Value.ETag }, cancellationToken: cancellationToken);
                return Outcome.Failed;
            }

            if (!await source.ExistsAsync(cancellationToken))
            {
                logger.LogWarning("Skipping {Source}: it was deleted while copying (part or set removed); removing the orphaned copy {Target}", source.Name, target.Name);
                await target.DeleteIfExistsAsync(conditions: new BlobRequestConditions { IfMatch = upload.Value.ETag }, cancellationToken: cancellationToken);
                return Outcome.Skipped;
            }

            logger.LogInformation("Copied {Source} to {Target} ({Length} bytes)", source.Name, target.Name, content.LongLength);
            return Outcome.Copied;
        }
        catch (RequestFailedException error) when (error.Status == 412)
        {
            logger.LogInformation("Skipping {Source}: {Target} was replaced by a newer upload while copying; left untouched", source.Name, target.Name);
            return Outcome.Skipped;
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error, "Failed to copy {Source} to {Target}", source.Name, target.Name);
            return Outcome.Failed;
        }
    }

    private static bool HashesEqual(byte[]? left, byte[]? right) =>
        left is { Length: > 0 } && right is { Length: > 0 } && left.AsSpan().SequenceEqual(right);

    internal static bool TryParseLegacyPath(string blobName, out Guid setId, out Guid partId)
    {
        setId = partId = Guid.Empty;
        var segments = blobName.Split('/');
        return segments.Length == 2
            && segments[1].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(segments[0], out setId)
            && Guid.TryParse(segments[1][..^".pdf".Length], out partId);
    }

    /// <summary>Entry point for <c>dotnet SheetMusic.Api.dll --copy-note-blobs</c>; non-zero exit code if any copy failed.</summary>
    public static async Task<int> RunAsAppEntryPointAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var job = ActivatorUtilities.CreateInstance<NoteBlobCopyJob>(scope.ServiceProvider);
        try
        {
            var report = await job.RunAsync();
            Console.WriteLine($"Note blob copy: copied={report.Copied} skipped={report.Skipped} failed={report.Failed}");
            return report.Failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Note blob copy failed: {ex}");
            return 1;
        }
    }
}
