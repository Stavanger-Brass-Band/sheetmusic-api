using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>The band (and its organization) a list request is narrowed to; both <c>null</c> means no narrowing.</summary>
public sealed record BandListScope(Guid? BandId, Guid? OrganizationId)
{
    public static readonly BandListScope None = new(null, null);
}

/// <summary>
/// Resolves the active band for list endpoints from the <c>X-Band-Id</c> header (#502). The header only narrows
/// lists; the security boundary stays membership and the global query filters (#498). Single-resource endpoints
/// must not use this.
/// </summary>
public class ActiveBandScope(IHttpContextAccessor httpContextAccessor, ITenantContext tenantContext, SheetMusicContext db)
{
    public const string HeaderName = "X-Band-Id";

    /// <summary>
    /// Header present → that band, or <see cref="NotFoundError"/> when it is malformed, unknown or unreachable.
    /// Header missing → the user's only band, or no narrowing when the user reaches zero or several bands.
    /// </summary>
    public BandListScope GetListScope()
    {
        var headerValues = httpContextAccessor.HttpContext?.Request.Headers[HeaderName] ?? default;
        var header = headerValues.FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(header))
        {
            if (!Guid.TryParse(header, out var bandId) || !tenantContext.BandIds.Contains(bandId))
                throw new NotFoundError($"band/{header}");

            return ForBand(bandId) ?? throw new NotFoundError($"band/{header}");
        }

        return tenantContext.BandIds.Count == 1 ? ForBand(tenantContext.BandIds.First()) ?? BandListScope.None : BandListScope.None;
    }

    /// <summary>
    /// The organization new catalog rows (sets, parts, categories) are created in (#503): the active band's
    /// organization when <c>X-Band-Id</c> is sent, otherwise the user's only organization. A user in several
    /// organizations must send the header (400); a user in none cannot create catalog rows (404).
    /// </summary>
    public Guid GetWriteOrganizationId()
    {
        var header = httpContextAccessor.HttpContext?.Request.Headers[HeaderName].FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(header))
            return GetListScope().OrganizationId!.Value;

        return tenantContext.OrganizationIds.Count switch
        {
            1 => tenantContext.OrganizationIds.First(),
            0 => throw new NotFoundError("organization", "No organization found for the current user"),
            _ => throw new MissingInputError(HeaderName)
        };
    }

    /// <summary>
    /// The band new band-level rows (projects, musicians) are created in (#503): the <c>X-Band-Id</c> band when sent.
    /// Without the header: the user's only reachable band, else the only band the user is a direct member of, else
    /// (for a user in a single organization) that organization's first reachable band by sort order. Otherwise the
    /// header is required (400); a user reaching no band cannot create band-level rows (404).
    /// </summary>
    public async Task<BandListScope> GetWriteBandAsync(CancellationToken cancellationToken = default)
    {
        var header = httpContextAccessor.HttpContext?.Request.Headers[HeaderName].FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(header))
            return GetListScope();

        var reachableBandIds = tenantContext.BandIds;
        if (reachableBandIds.Count == 0)
            throw new NotFoundError("band", "No band found for the current user");

        if (reachableBandIds.Count == 1)
            return ForBand(reachableBandIds.First()) ?? throw new NotFoundError("band", "No band found for the current user");

        var directBandIds = tenantContext.Memberships
            .Where(m => m.BandId is { } bandId && reachableBandIds.Contains(bandId))
            .Select(m => m.BandId!.Value)
            .Distinct()
            .ToList();
        if (directBandIds.Count == 1 && ForBand(directBandIds[0]) is { } directBand)
            return directBand;

        if (directBandIds.Count == 0 && tenantContext.OrganizationIds.Count == 1)
        {
            var organizationId = tenantContext.OrganizationIds.First();
            var candidateIds = reachableBandIds.ToList();
            var firstBandId = await db.Bands
                .Where(band => band.OrganizationId == organizationId && !band.Inactive && candidateIds.Contains(band.Id))
                .OrderBy(band => band.SortOrder)
                .ThenBy(band => band.Name)
                .Select(band => (Guid?)band.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (firstBandId is { } bandId && ForBand(bandId) is { } firstBand)
                return firstBand;
        }

        throw new MissingInputError(HeaderName);
    }

    private BandListScope? ForBand(Guid bandId) =>
        tenantContext.GetBandOrganizationId(bandId) is { } organizationId ? new BandListScope(bandId, organizationId) : null;
}
