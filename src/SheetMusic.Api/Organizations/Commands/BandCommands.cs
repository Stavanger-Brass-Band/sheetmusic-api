using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Organizations.RequestModels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

public record AddBand(Guid OrganizationId, BandRequest Request) : IRequest<Band>
{
    public class Handler(SheetMusicContext db, AuditLog auditLog) : IRequestHandler<AddBand, Band>
    {
        public async Task<Band> Handle(AddBand command, CancellationToken cancellationToken)
        {
            var name = command.Request.Name.Trim();
            try
            {
                await BandNameGuard.EnsureUniqueAsync(db, command.OrganizationId, name, excludeBandId: null, cancellationToken);
            }
            catch (BandAlreadyExistsError)
            {
                await auditLog.RecordRefusedAsync(BandAudit.Entry(BandAudit.Created, command.OrganizationId, bandId: null,
                    BandAudit.AlreadyExistsReason));
                throw;
            }

            var band = new Band
            {
                Id = Guid.NewGuid(),
                OrganizationId = command.OrganizationId,
                Name = name,
                ShortName = command.Request.ShortName.Trim(),
                SortOrder = command.Request.SortOrder,
                Inactive = command.Request.Inactive,
                AllowSelfRegistration = command.Request.AllowSelfRegistration
            };

            db.Bands.Add(band);
            auditLog.Add(BandAudit.Entry(BandAudit.Created, band.OrganizationId, band.Id));
            auditLog.AddFlagChanges(band, wasInactive: false, allowedSelfRegistration: false);
            await db.SaveChangesAsync(cancellationToken);

            return band;
        }
    }
}

/// <summary>Updates the band's name, short name, sort order, inactive flag and self-registration setting.</summary>
public record UpdateBand(Guid OrganizationId, Guid BandId, BandRequest Request) : IRequest<Band>
{
    public class Handler(SheetMusicContext db, AuditLog auditLog) : IRequestHandler<UpdateBand, Band>
    {
        public async Task<Band> Handle(UpdateBand command, CancellationToken cancellationToken)
        {
            var band = await db.Bands.SingleOrDefaultAsync(b => b.OrganizationId == command.OrganizationId && b.Id == command.BandId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{command.OrganizationId}/bands/{command.BandId}");

            var name = command.Request.Name.Trim();
            try
            {
                await BandNameGuard.EnsureUniqueAsync(db, command.OrganizationId, name, band.Id, cancellationToken);
            }
            catch (BandAlreadyExistsError)
            {
                await auditLog.RecordRefusedAsync(BandAudit.Entry(BandAudit.Updated, command.OrganizationId, band.Id,
                    BandAudit.AlreadyExistsReason));
                throw;
            }

            var shortName = command.Request.ShortName.Trim();
            var detailsChanged = band.Name != name || band.ShortName != shortName || band.SortOrder != command.Request.SortOrder;
            var wasInactive = band.Inactive;
            var allowedSelfRegistration = band.AllowSelfRegistration;

            band.Name = name;
            band.ShortName = shortName;
            band.SortOrder = command.Request.SortOrder;
            band.Inactive = command.Request.Inactive;
            band.AllowSelfRegistration = command.Request.AllowSelfRegistration;

            if (detailsChanged)
                auditLog.Add(BandAudit.Entry(BandAudit.Updated, command.OrganizationId, band.Id));
            auditLog.AddFlagChanges(band, wasInactive, allowedSelfRegistration);

            await db.SaveChangesAsync(cancellationToken);

            return band;
        }
    }
}

internal static class BandNameGuard
{
    /// <summary>Throws 409 when another band in the organization already uses the name (backs IX_Bands_OrganizationId_Name).</summary>
    public static async Task EnsureUniqueAsync(SheetMusicContext db, Guid organizationId, string name, Guid? excludeBandId, CancellationToken cancellationToken)
    {
        var nameLower = name.ToLower();
        if (await db.Bands.AnyAsync(b => b.OrganizationId == organizationId && b.Id != excludeBandId && b.Name.ToLower() == nameLower, cancellationToken))
            throw new BandAlreadyExistsError(name);
    }
}