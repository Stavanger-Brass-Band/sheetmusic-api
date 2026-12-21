using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public class AssignPartsToUser(Guid userId, Guid bandId, IReadOnlyList<Guid> partIds) : IRequest
{
    public Guid UserId { get; } = userId;
    public Guid BandId { get; } = bandId;
    public IReadOnlyList<Guid> PartIds { get; } = partIds;

    public class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager) : IRequestHandler<AssignPartsToUser>
    {
        public async Task Handle(AssignPartsToUser request, CancellationToken cancellationToken)
        {
            var user = await userManager.FindByIdAsync(request.UserId.ToString())
                ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

            var bandId = request.BandId;

            var musician = await db.Musicians
                .SingleOrDefaultAsync(m => m.BandId == bandId && m.ApplicationUserId == request.UserId, cancellationToken);

            if (musician is null)
            {
                musician = new Musician
                {
                    Id = Guid.NewGuid(),
                    Name = user.DisplayName,
                    ApplicationUserId = user.Id,
                    BandId = bandId
                };
                await db.Musicians.AddAsync(musician, cancellationToken);
            }

            var organizationId = await db.Bands
                .Where(band => band.Id == bandId)
                .Select(band => band.OrganizationId)
                .SingleAsync(cancellationToken);

            // A musician only gets parts from its band's organization's catalog (#503).
            var existingPartIds = await db.MusicParts
                .Where(part => request.PartIds.Contains(part.Id) && part.OrganizationId == organizationId)
                .Select(part => part.Id)
                .ToListAsync(cancellationToken);

            if (existingPartIds.Count != request.PartIds.Count)
                throw new NotFoundError("parts", "One or more parts were not found");

            var existingAssignments = await db.Set<MusicianMusicPart>()
                .Where(assignment => assignment.MusicianId == musician.Id)
                .ToListAsync(cancellationToken);
            db.RemoveRange(existingAssignments);

            foreach (var partId in request.PartIds)
            {
                await db.Set<MusicianMusicPart>().AddAsync(new MusicianMusicPart
                {
                    Id = Guid.NewGuid(),
                    MusicianId = musician.Id,
                    MusicPartId = partId
                }, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }
}