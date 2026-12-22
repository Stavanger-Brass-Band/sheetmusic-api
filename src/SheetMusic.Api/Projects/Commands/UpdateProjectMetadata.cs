using MediatR;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Projects.Queries;
using SheetMusic.Api.Projects.RequestModels;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Projects.Commands;

public class UpdateProjectMetadata(string identifier, UpdateProjectRequest request) : IRequest
{
    private readonly string identifier = identifier;
    private readonly UpdateProjectRequest request = request;

    public class Handler(SheetMusicContext db, IMediator mediator, AuditLog auditLog) : IRequestHandler<UpdateProjectMetadata>
    {
        public async Task Handle(UpdateProjectMetadata command, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(command.request.Name))
                throw new MissingInputError(nameof(command.request.Name));

            var project = await mediator.Send(new GetProject(command.identifier));

            project.Name = command.request.Name;
            project.Comments = command.request.Comments;
            project.StartDate = command.request.StartDate;
            project.EndDate = command.request.EndDate;

            if (db.ChangeTracker.HasChanges())
                auditLog.Add(await ProjectAudit.EntryAsync(db, ProjectAudit.Updated, project, cancellationToken));

            await db.SaveChangesAsync();
        }
    }
}
