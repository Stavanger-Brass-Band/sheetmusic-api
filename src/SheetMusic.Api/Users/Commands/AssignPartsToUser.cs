using MediatR;
using Microsoft.AspNetCore.Identity;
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

namespace SheetMusic.Api.Users.Commands;

public class AssignPartsToUser(Guid userId, Guid bandId, Guid organizationId, IReadOnlyList<Guid> partIds) : IRequest
{
    public Guid UserId { get; } = userId;
    public Guid BandId { get; } = bandId;
    public Guid OrganizationId { get; } = organizationId;
    public IReadOnlyList<Guid> PartIds { get; } = partIds;

    public class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager, AuditLog auditLog) : IRequestHandler<AssignPartsToUser>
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

            // A musician only gets parts from its band's organization's catalog (#503).
            var existingPartIds = await db.MusicParts
                .Where(part => part.OrganizationId == request.OrganizationId && request.PartIds.Contains(part.Id))
                .Select(part => part.Id)
                .ToListAsync(cancellationToken);

            if (existingPartIds.Count != request.PartIds.Count)
                throw new NotFoundError("parts", "One or more parts were not found");

            var existingAssignments = await db.Set<MusicianMusicPart>()
                .Where(assignment => assignment.MusicianId == musician.Id)
                .ToListAsync(cancellationToken);
            var changed = !existingAssignments.Select(assignment => assignment.MusicPartId).ToHashSet().SetEquals(request.PartIds);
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

            if (changed)
            {
                auditLog.Add(new AuditEntry(MembershipAuditActions.PartsAssigned, "user")
                {
                    TargetId = request.UserId,
                    OrganizationId = request.OrganizationId,
                    BandId = bandId
                });
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }
}