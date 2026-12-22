using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

public class AddCategory(string name, bool inactive) : IRequest<Category>
{
    public string Name { get; } = name;
    public bool Inactive { get; } = inactive;

    public class Handler(SheetMusicContext db, ActiveBandScope bandScope, AuditLog auditLog) : IRequestHandler<AddCategory, Category>
    {
        public async Task<Category> Handle(AddCategory request, CancellationToken cancellationToken)
        {
            var nameLower = request.Name.ToLower();
            var organizationId = bandScope.GetWriteOrganizationId();

            if (await db.Categories.AnyAsync(c => c.OrganizationId == organizationId && c.Name != null && c.Name.ToLower() == nameLower, cancellationToken))
                throw new CategoryAlreadyExistsError(request.Name);

            var category = new Category
            {
                Id = Guid.NewGuid(),
                Name = request.Name,
                Inactive = request.Inactive,
                OrganizationId = organizationId
            };

            db.Categories.Add(category);
            auditLog.Add(CategoryAudit.Entry(CategoryAudit.Created, category));

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException e) when (e.IsUniqueViolation())
            {
                throw new CategoryAlreadyExistsError(request.Name);
            }

            return category;
        }
    }
}
