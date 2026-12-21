using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>
/// Tenant contexts for tests that create a <see cref="Database.SheetMusicContext"/> by hand: without one the
/// tenant query filters (#498) hide every row.
/// </summary>
public static class TestTenant
{
    /// <summary>An organization-wide admin in each of <paramref name="organizationIds"/>.</summary>
    public static TenantContext For(params Guid[] organizationIds)
    {
        var tenant = new TenantContext();
        tenant.Initialize(Guid.NewGuid(), organizationIds.Select(id => new TenantMembership(id, null, Roles.Admin)), new Dictionary<Guid, Guid>());
        return tenant;
    }
}
