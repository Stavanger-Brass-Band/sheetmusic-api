using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Projects;

/// <summary>Audit action names and target type of projects (see docs/audit-log.md).</summary>
internal static class ProjectAudit
{
    public const string Created = "project.created";
    public const string Updated = "project.updated";
    public const string Deleted = "project.deleted";
    public const string SetsAssigned = "project.sets.assigned";
    public const string SetRemoved = "project.set.removed";

    public const string ProjectTarget = "project";

    /// <summary>The event belongs to the project's band and that band's organization.</summary>
    public static async Task<AuditEntry> EntryAsync(SheetMusicContext db, string action, Project project, CancellationToken cancellationToken) =>
        new(action, ProjectTarget)
        {
            TargetId = project.Id,
            BandId = project.BandId,
            OrganizationId = await db.Bands
                .Where(band => band.Id == project.BandId)
                .Select(band => band.OrganizationId)
                .SingleAsync(cancellationToken)
        };
}
