using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Search;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts;

/// <summary>
/// Brings the part index up to date for single parts, without touching other documents (#653).
/// </summary>
public class PartIndexUpdater(SheetMusicContext db, IIndexAdminService indexAdminService, ILogger<PartIndexUpdater> logger)
{
    /// <summary>
    /// Uploads the indexable parts among <paramref name="partIds"/> and removes the others (deleted or no longer
    /// indexable) from the index. Call it after the database change is committed. It never throws: the change is
    /// already saved, and a rebuild (<c>POST /parts/index</c>) repairs the index. For the same reason it takes no
    /// cancellation token, so an aborted request does not leave the index behind.
    /// </summary>
    public async Task UpdateAsync(IReadOnlyCollection<Guid> partIds)
    {
        if (partIds.Count == 0)
            return;

        try
        {
            var parts = await db.MusicParts
                .AsNoTracking()
                .Include(p => p.Aliases)
                .Where(p => partIds.Contains(p.Id) && p.Indexable)
                .ToListAsync();

            if (parts.Count > 0)
                await indexAdminService.FillIndexAsync(parts.Select(PartIndex.From).ToList());

            var removed = partIds.Except(parts.Select(p => p.Id)).Select(id => id.ToString()).ToList();
            if (removed.Count > 0)
                await indexAdminService.RemoveFromIndexAsync<PartIndex>(removed);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to update the part index for parts {PartIds}. Rebuild the organization's index to repair it.", string.Join(", ", partIds));
        }
    }
}
