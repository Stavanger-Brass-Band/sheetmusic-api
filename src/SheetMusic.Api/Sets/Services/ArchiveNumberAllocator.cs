using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Sets.Errors;

namespace SheetMusic.Api.Sets.Services;

/// <summary>
/// Gives new sets the next archive number within their organization.
/// </summary>
public static class ArchiveNumberAllocator
{
    private const int MaxAttempts = 3;

    /// <summary>
    /// Adds <paramref name="set"/> with the next free archive number in its organization and saves it. When a
    /// concurrent create takes the same number first, the unique index rejects the save and a new number is
    /// allocated; after <see cref="MaxAttempts"/> collisions it gives up with <see cref="ArchiveNumberOccupiedError"/>.
    /// </summary>
    public static async Task AddWithNextArchiveNumberAsync(SheetMusicContext db, SheetMusicSet set, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            set.ArchiveNumber = await NextArchiveNumberAsync(db, set.OrganizationId, cancellationToken);
            db.SheetMusicSets.Add(set);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException e) when (e.IsUniqueViolation())
            {
                db.Entry(set).State = EntityState.Detached;

                if (attempt == MaxAttempts)
                    throw new ArchiveNumberOccupiedError(set.ArchiveNumber);
            }
        }
    }

    private static async Task<int> NextArchiveNumberAsync(SheetMusicContext db, Guid organizationId, CancellationToken cancellationToken) =>
        (await db.SheetMusicSets
            .Where(s => s.OrganizationId == organizationId)
            .MaxAsync(s => (int?)s.ArchiveNumber, cancellationToken) ?? 0) + 1;
}
