using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

/// <summary>
/// Adds an existing account, found by <see cref="Email"/>, as <c>Musikant</c> in <see cref="BandId"/> of
/// <see cref="OrganizationId"/> (#562). Idempotent. The caller must already be authorized as Admin in that organization.
/// Only the new membership is written; the account and its memberships elsewhere are left untouched.
/// </summary>
public class AddMember(string email, Guid organizationId, Guid bandId) : IRequest
{
    public string Email { get; } = email;
    public Guid OrganizationId { get; } = organizationId;
    public Guid BandId { get; } = bandId;

    public class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager) : IRequestHandler<AddMember>
    {
        public async Task Handle(AddMember request, CancellationToken cancellationToken)
        {
            var user = await userManager.FindByEmailAsync(request.Email)
                ?? throw new NotFoundError("users", "User not found");

            var exists = await db.Memberships.AnyAsync(m => m.UserId == user.Id
                && m.OrganizationId == request.OrganizationId
                && m.BandId == request.BandId
                && m.Role == Roles.Musikant, cancellationToken);

            if (exists)
                return;

            db.Memberships.Add(new()
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                OrganizationId = request.OrganizationId,
                BandId = request.BandId,
                Role = Roles.Musikant
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
