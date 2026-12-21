using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.RequestModels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

public record AddBand(Guid OrganizationId, BandRequest Request) : IRequest<Band>
{
    public class Handler(SheetMusicContext db) : IRequestHandler<AddBand, Band>
    {
        public async Task<Band> Handle(AddBand command, CancellationToken cancellationToken)
        {
            var band = new Band
            {
                Id = Guid.NewGuid(),
                OrganizationId = command.OrganizationId,
                Name = command.Request.Name.Trim(),
                ShortName = command.Request.ShortName.Trim(),
                SortOrder = command.Request.SortOrder,
                Inactive = command.Request.Inactive
            };

            db.Bands.Add(band);
            await db.SaveChangesAsync(cancellationToken);

            return band;
        }
    }
}

/// <summary>Updates the band's name, short name, sort order and inactive flag. Bands are never hard-deleted.</summary>
public record UpdateBand(Guid OrganizationId, Guid BandId, BandRequest Request) : IRequest<Band>
{
    public class Handler(SheetMusicContext db) : IRequestHandler<UpdateBand, Band>
    {
        public async Task<Band> Handle(UpdateBand command, CancellationToken cancellationToken)
        {
            var band = await db.Bands.SingleOrDefaultAsync(b => b.OrganizationId == command.OrganizationId && b.Id == command.BandId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{command.OrganizationId}/bands/{command.BandId}");

            band.Name = command.Request.Name.Trim();
            band.ShortName = command.Request.ShortName.Trim();
            band.SortOrder = command.Request.SortOrder;
            band.Inactive = command.Request.Inactive;

            await db.SaveChangesAsync(cancellationToken);

            return band;
        }
    }
}
