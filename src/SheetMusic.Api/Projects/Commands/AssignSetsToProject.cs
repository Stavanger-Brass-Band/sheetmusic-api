using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Projects.Commands;

/// <summary>
/// Connects the given sets to a project, appending any that are not yet assigned. The order of
/// <paramref name="setIds"/> determines the sort order of those sets - sets already assigned to the
/// project are moved to match their position in the list, so this command also covers reordering.
/// </summary>
public class AssignSetsToProject(Guid projectId, IReadOnlyList<Guid> setIds) : IRequest
{
    public Guid ProjectId { get; } = projectId;
    public IReadOnlyList<Guid> SetIds { get; } = setIds;

    public class Handler(SheetMusicContext db, AuditLog auditLog) : IRequestHandler<AssignSetsToProject>
    {
        public async Task Handle(AssignSetsToProject request, CancellationToken cancellationToken)
        {
            var project = await db.Projects
                .Where(p => p.Id == request.ProjectId)
                .Join(db.Bands, p => p.BandId, b => b.Id, (p, b) => new { p.BandId, b.OrganizationId })
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundError($"projects/{request.ProjectId}", "Project was not found");
            var organizationId = project.OrganizationId;

            // A project only takes sets from its own organization's archive (#503).
            var distinctSetIds = request.SetIds.Distinct().ToList();
            var sameOrganizationSetIds = await db.SheetMusicSets
                .Where(s => distinctSetIds.Contains(s.Id) && s.OrganizationId == organizationId)
                .Select(s => s.Id)
                .ToListAsync(cancellationToken);

            var foreignSetIds = distinctSetIds.Except(sameOrganizationSetIds).ToList();
            if (foreignSetIds.Count > 0)
                throw new NotFoundError($"sets/{foreignSetIds[0]}", "Set was not found");

            var connections = await db.ProjectSheetMusicSets
                .Where(c => c.ProjectId == request.ProjectId)
                .ToListAsync(cancellationToken);

            var connectionsBySetId = connections.ToDictionary(c => c.SheetMusicSetId);
            var nextSortOrder = connections.Count > 0 ? connections.Max(c => c.SortOrder) + 1 : 0;

            for (var index = 0; index < request.SetIds.Count; index++)
            {
                var setId = request.SetIds[index];

                if (connectionsBySetId.TryGetValue(setId, out var existingConnection))
                {
                    existingConnection.SortOrder = index;
                    continue;
                }

                await db.ProjectSheetMusicSets.AddAsync(new ProjectSheetMusicSet
                {
                    Id = Guid.NewGuid(),
                    ProjectId = request.ProjectId,
                    SheetMusicSetId = setId,
                    SortOrder = nextSortOrder++
                }, cancellationToken);
            }

            if (db.ChangeTracker.HasChanges())
            {
                auditLog.Add(new AuditEntry(ProjectAudit.SetsAssigned, ProjectAudit.ProjectTarget)
                {
                    TargetId = request.ProjectId,
                    OrganizationId = organizationId,
                    BandId = project.BandId
                });
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
