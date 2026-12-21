using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Organizations.RequestModels;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Creates an organization. Platform admin only; the creator gets no membership, so the new organization's data stays
/// out of reach until a membership is added.
/// </summary>
public sealed class CreateOrganization(CreateOrganizationRequest request) : IRequest<Organization>
{
    public CreateOrganizationRequest Request { get; } = request;

    public sealed class Handler(SheetMusicContext db) : IRequestHandler<CreateOrganization, Organization>
    {
        public async Task<Organization> Handle(CreateOrganization command, CancellationToken cancellationToken)
        {
            var request = command.Request;

            // Approved cross-tenant path (#498, platform admin #505): slugs are unique across all organizations, so
            // the check must see every organization, not only the caller's. Organizations have no query filter today;
            // keep this check unfiltered (IgnoreQueryFilters) if one is ever added.
            if (await db.Organizations.AnyAsync(o => o.Slug == request.Slug, cancellationToken))
                throw new OrganizationSlugInUseError(request.Slug);

            var organization = new Organization
            {
                Id = Guid.NewGuid(),
                Name = request.Name.Trim(),
                ShortName = request.ShortName.Trim(),
                Slug = request.Slug
            };

            db.Organizations.Add(organization);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Lost a race against a concurrent create with the same slug (unique index IX_Organizations_Slug).
                throw new OrganizationSlugInUseError(request.Slug);
            }

            return organization;
        }
    }
}
