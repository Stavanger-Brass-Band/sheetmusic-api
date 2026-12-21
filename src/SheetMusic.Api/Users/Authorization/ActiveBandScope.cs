using Microsoft.AspNetCore.Http;
using SheetMusic.Api.Errors;
using System;
using System.Linq;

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
public class ActiveBandScope(IHttpContextAccessor httpContextAccessor, ITenantContext tenantContext)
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

    private BandListScope? ForBand(Guid bandId) =>
        tenantContext.GetBandOrganizationId(bandId) is { } organizationId ? new BandListScope(bandId, organizationId) : null;
}
