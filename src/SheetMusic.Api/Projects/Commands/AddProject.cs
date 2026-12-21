using MediatR;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Projects.RequestModels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Projects.Commands;

public class AddProject(NewProjectRequest request, Guid bandId) : IRequest<Project>
{
    public Guid BandId { get; } = bandId;
    public NewProjectRequest Request { get; } = request;

    public class Handler(SheetMusicContext db) : IRequestHandler<AddProject, Project>
    {
        public async Task<Project> Handle(AddProject command, CancellationToken cancellationToken)
        {
            var project = new Project
            {
                Id = Guid.NewGuid(),
                Name = command.Request.Name,
                StartDate = command.Request.StartDate,
                EndDate = command.Request.EndDate,
                Comments = command.Request.Comments,
                BandId = command.BandId
            };

            await db.Projects.AddAsync(project, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);

            return project;
        }
    }
}
