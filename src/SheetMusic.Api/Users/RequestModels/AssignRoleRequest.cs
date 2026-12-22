using FluentValidation;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Users.Authorization;
using System;

namespace SheetMusic.Api.Users.RequestModels;

public class AssignRoleRequest
{
    /// <summary>
    /// The name of the role to assign. Must be one of <c>Admin</c>, <c>Noteansvarlig</c>, <c>Musikant</c>, <c>Arkivleser</c> or <c>Prosjektleder</c>.
    /// </summary>
    [DocumentedAsRequired]
    public string RoleName { get; set; } = null!;

    /// <summary>
    /// The band the role applies to. Required for band roles (<c>Musikant</c>, <c>Prosjektleder</c>); must be omitted otherwise.
    /// </summary>
    public Guid? BandId { get; set; }

    /// <summary>
    /// The organization the role applies to. Required for organization roles (<c>Arkivleser</c>, <c>Noteansvarlig</c>,
    /// <c>Admin</c>); must be omitted otherwise.
    /// </summary>
    public Guid? OrganizationId { get; set; }

    public class Validator : AbstractValidator<AssignRoleRequest>
    {
        public Validator()
        {
            RuleFor(r => r.RoleName)
                .NotEmpty().WithMessage("A role name is required.")
                .Must(roleName => Roles.All.Contains(roleName))
                .WithMessage($"Role name must be one of: {string.Join(", ", Roles.All)}.");

            RuleFor(r => r)
                .Must(r => RoleScope.IsValid(r.RoleName, r.BandId, r.OrganizationId))
                .When(r => Roles.All.Contains(r.RoleName))
                .WithName("scope")
                .WithMessage(r => RoleScope.Describe(r.RoleName));
        }
    }
}
