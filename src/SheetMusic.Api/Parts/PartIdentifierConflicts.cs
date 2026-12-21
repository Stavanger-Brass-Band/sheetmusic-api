using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts;

internal static class PartIdentifierConflicts
{
    /// <summary>
    /// Checks whether <paramref name="identifier"/> is the name, or an enabled alias, of a part in
    /// <paramref name="organizationId"/> other than <paramref name="partId"/>. Part lookups resolve a string
    /// by name or enabled alias, so such a collision would make the string resolve to two parts.
    /// </summary>
    public static async Task<bool> IsUsedByOtherPartAsync(SheetMusicContext db, Guid organizationId, Guid partId, string identifier, CancellationToken cancellationToken)
    {
        var identifierLower = identifier.ToLower();

        return await db.MusicParts.AnyAsync(p => p.OrganizationId == organizationId && p.Id != partId && p.Name.ToLower() == identifierLower, cancellationToken)
            || await db.MusicPartAliases.AnyAsync(a => a.Enabled && a.MusicPart.OrganizationId == organizationId && a.MusicPartId != partId && a.Alias.ToLower() == identifierLower, cancellationToken);
    }
}
