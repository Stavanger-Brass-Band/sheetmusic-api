using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets.Errors;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Services;

/// <remarks>Only <see cref="Invalid"/> files may be removed.</remarks>
public enum StoredPartFileState { Valid, Invalid, Unreadable, Missing }

public sealed record StoredPartFile(StoredPartFileState State, long SizeInBytes = 0);

/// <summary>
/// Checks part files that are already stored, across all organizations, for platform admins (#637).
/// </summary>
public static class StoredPartFiles
{
    /// <summary>
    /// Every organization's parts, with <c>Set</c> and <c>Part</c> loaded. The platform admin is not a member, so the
    /// tenant filters are bypassed: allowlisted here (#498, see SheetMusicContext).
    /// </summary>
    public static IQueryable<SheetMusicPart> AllParts(SheetMusicContext db) =>
        db.SheetMusicParts
            .IgnoreQueryFilters()
            .Include(part => part.Set)
            .Include(part => part.Part);

    /// <summary>
    /// <see cref="StoredPartFileState.Invalid"/> only when every stored copy was read in full and is empty or has no
    /// PDF header. Storage failures and cancellation propagate, so they can never lead to a removal.
    /// </summary>
    public static async Task<StoredPartFile> InspectAsync(IBlobClient blobClient, SheetMusicPart partOnSet, CancellationToken cancellationToken)
    {
        var identifier = PartRelatedToSet.For(partOnSet);
        var file = await InspectBlobAsync(blobClient, identifier, cancellationToken);
        if (file.State != StoredPartFileState.Invalid || !identifier.HasLegacyFallback)
            return file;

        // Removal also deletes the legacy blob (#510), which the read above only reaches when the other one is absent.
        // An identifier without an organization addresses the legacy path only.
        var legacy = await InspectBlobAsync(blobClient, new PartRelatedToSet(identifier.SetId, identifier.PartId, null), cancellationToken);
        return legacy.State is StoredPartFileState.Valid or StoredPartFileState.Unreadable ? legacy : file;
    }

    private static async Task<StoredPartFile> InspectBlobAsync(IBlobClient blobClient, PartRelatedToSet identifier, CancellationToken cancellationToken)
    {
        Stream stored;
        try
        {
            stored = await blobClient.GetMusicPartContentStreamAsync(identifier, cancellationToken);
        }
        catch (NotFoundError)
        {
            return new StoredPartFile(StoredPartFileState.Missing);
        }

        await using (stored)
        {
            using var content = new MemoryStream();
            await stored.CopyToAsync(content, cancellationToken);
            content.Position = 0;

            // Viewers open some files PdfSharp rejects, so only a file without a PDF header counts as not a PDF.
            if (!HasPdfHeader(content.GetBuffer().AsSpan(0, (int)content.Length)))
                return new StoredPartFile(StoredPartFileState.Invalid, content.Length);

            try
            {
                using var validated = await PdfContent.ReadValidatedAsync(content, cancellationToken);
                return new StoredPartFile(StoredPartFileState.Valid, content.Length);
            }
            // Running out of memory while parsing says nothing about the file.
            catch (InvalidPartsPdfError error) when (error.InnerException is not OutOfMemoryException)
            {
                return new StoredPartFile(StoredPartFileState.Unreadable, content.Length);
            }
        }
    }

    private static bool HasPdfHeader(ReadOnlySpan<byte> content) =>
        content[..Math.Min(content.Length, 1024)].IndexOf("%PDF-"u8) >= 0;
}
