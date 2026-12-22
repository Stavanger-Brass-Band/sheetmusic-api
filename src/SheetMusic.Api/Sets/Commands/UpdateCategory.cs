using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.RequestModels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

public class UpdateCategory(Guid categoryId, CategoryRequest request) : IRequest
{
    public Guid CategoryId { get; } = categoryId;
    public CategoryRequest Request { get; } = request;

    public class Handler(SheetMusicContext db, AuditLog auditLog) : IRequestHandler<UpdateCategory>
    {
        public async Task Handle(UpdateCategory request, CancellationToken cancellationToken)
        {
            var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == request.CategoryId, cancellationToken);

            if (category is null)
                throw new NotFoundError(request.CategoryId.ToString(), "Category was not found");

            var nameLower = request.Request.Name.ToLower();

            if (await db.Categories.AnyAsync(c => c.Id != request.CategoryId && c.OrganizationId == category.OrganizationId && c.Name != null && c.Name.ToLower() == nameLower, cancellationToken))
                throw new CategoryAlreadyExistsError(request.Request.Name);

            category.Name = request.Request.Name;
            category.Inactive = request.Request.Inactive ?? category.Inactive;

            if (db.ChangeTracker.HasChanges())
                auditLog.Add(CategoryAudit.Entry(CategoryAudit.Updated, category));

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException e) when (e.IsUniqueViolation())
            {
                throw new CategoryAlreadyExistsError(request.Request.Name);
            }
        }
    }
}
