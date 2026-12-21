using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Queries;

/// <summary>All bands (active and inactive) in the organization, ordered by <see cref="Band.SortOrder"/>.</summary>
public record GetBandsInOrganization(Guid OrganizationId) : IRequest<List<Band>>
{
    public class Handler(SheetMusicContext db) : IRequestHandler<GetBandsInOrganization, List<Band>>
    {
        public Task<List<Band>> Handle(GetBandsInOrganization request, CancellationToken cancellationToken) =>
            db.Bands
                .AsNoTracking()
                .Where(b => b.OrganizationId == request.OrganizationId)
                .OrderBy(b => b.SortOrder)
                .ThenBy(b => b.Name)
                .ToListAsync(cancellationToken);
    }
}

/// <summary>The band, or <c>null</c> when it does not exist in the organization.</summary>
public record GetBandInOrganization(Guid OrganizationId, Guid BandId) : IRequest<Band?>
{
    public class Handler(SheetMusicContext db) : IRequestHandler<GetBandInOrganization, Band?>
    {
        public Task<Band?> Handle(GetBandInOrganization request, CancellationToken cancellationToken) =>
            db.Bands
                .AsNoTracking()
                .SingleOrDefaultAsync(b => b.OrganizationId == request.OrganizationId && b.Id == request.BandId, cancellationToken);
    }
}
