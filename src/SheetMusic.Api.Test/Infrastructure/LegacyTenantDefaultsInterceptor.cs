using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>
/// Most integration tests seed catalogue rows without an organization or band; they predate the tenant columns (#495).
/// SQL Server rejects such rows, but the in-memory provider stores <see cref="Guid.Empty"/>, which the tenant query
/// filters (#498) then hide. This gives those rows the SBB organization and band, the single tenant they were written
/// for. Rows seeded with an explicit owner, like the two-organization tests, are left alone.
/// </summary>
public sealed class LegacyTenantDefaultsInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ApplyDefaults(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        ApplyDefaults(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void ApplyDefaults(DbContext? context)
    {
        if (context is null)
            return;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Added)
                continue;

            switch (entry.Entity)
            {
                case SheetMusicSet { OrganizationId: var id } set when id == Guid.Empty:
                    set.OrganizationId = TenantSeed.StavangerBrassBandOrganizationId;
                    break;
                case MusicPart { OrganizationId: var id } part when id == Guid.Empty:
                    part.OrganizationId = TenantSeed.StavangerBrassBandOrganizationId;
                    break;
                case Category { OrganizationId: var id } category when id == Guid.Empty:
                    category.OrganizationId = TenantSeed.StavangerBrassBandOrganizationId;
                    break;
                case Project { BandId: var id } project when id == Guid.Empty:
                    project.BandId = TenantSeed.SbbBandId;
                    break;
                case Musician { BandId: var id } musician when id == Guid.Empty:
                    musician.BandId = TenantSeed.SbbBandId;
                    break;
            }
        }
    }
}
