using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Organizations.RequestModels;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Creates an organization. Platform admin only; the creator gets no membership, so the new organization's data stays
/// out of reach until a membership is added, starting with <see cref="AppointFirstAdmin"/>.
/// </summary>
public sealed class CreateOrganization(CreateOrganizationRequest request) : IRequest<Organization>
{
    public CreateOrganizationRequest Request { get; } = request;

    public sealed class Handler(SheetMusicContext db, AuditLog auditLog) : IRequestHandler<CreateOrganization, Organization>
    {
        public async Task<Organization> Handle(CreateOrganization command, CancellationToken cancellationToken)
        {
            try
            {
                return await CreateAsync(command.Request, cancellationToken);
            }
            catch (OrganizationSlugInUseError error)
            {
                await auditLog.RecordRefusedAsync(new AuditEntry(OrganizationAudit.Created, OrganizationAudit.OrganizationTarget)
                {
                    ReasonCode = OrganizationAudit.ReasonFor(error)
                });
                throw;
            }
        }

        private async Task<Organization> CreateAsync(CreateOrganizationRequest request, CancellationToken cancellationToken)
        {
            // Slugs are unique across all organizations. Organizations carry no tenant query filter (#498), so this sees
            // every organization without IgnoreQueryFilters; add it (and allowlist it) only if a filter is ever added.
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
            auditLog.Add(new AuditEntry(OrganizationAudit.Created, OrganizationAudit.OrganizationTarget)
            {
                TargetId = organization.Id,
                OrganizationId = organization.Id
            });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Anything else than the slug, such as the audit event failing, is not the caller's conflict.
                if (!await db.Organizations.AnyAsync(o => o.Slug == request.Slug, cancellationToken))
                    throw;

                // Lost a race against a concurrent create with the same slug (unique index IX_Organizations_Slug).
                throw new OrganizationSlugInUseError(request.Slug);
            }

            return organization;
        }
    }
}
