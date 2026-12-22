using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Queries;

/// <param name="categoryIdentifier">Id or name.</param>
/// <param name="preferredOrganizationId">Which category wins when the caller's organizations share the name.</param>
public class GetCategory(string categoryIdentifier, Guid? preferredOrganizationId = null) : IRequest<Category?>
{
    public string CategoryIdentifier { get; } = categoryIdentifier;
    public Guid? PreferredOrganizationId { get; } = preferredOrganizationId;

    public class Handler(SheetMusicContext db, ITenantContext tenantContext) : IRequestHandler<GetCategory, Category?>
    {
        public async Task<Category?> Handle(GetCategory request, CancellationToken cancellationToken)
        {
            if (Guid.TryParse(request.CategoryIdentifier, out var guid))
            {
                return await db.Categories
                    .FirstOrDefaultAsync(c => c.Id == guid, cancellationToken: cancellationToken);
            }

            //ignore casing when comparing on name
            var nameLower = request.CategoryIdentifier.ToLower();
            // Category names are only unique per organization, so name lookups are scoped to the caller's organizations.
            var restrictToOrganizations = tenantContext.IsAuthenticated;
            var organizationIds = tenantContext.OrganizationIds.ToArray();

            return await db.Categories
                .OrderByDescending(c => c.OrganizationId == request.PreferredOrganizationId)
                .ThenBy(c => c.Id)
                .FirstOrDefaultAsync(c => (!restrictToOrganizations || organizationIds.Contains(c.OrganizationId)) && c.Name != null && c.Name.ToLower() == nameLower, cancellationToken: cancellationToken);
        }
    }
}
