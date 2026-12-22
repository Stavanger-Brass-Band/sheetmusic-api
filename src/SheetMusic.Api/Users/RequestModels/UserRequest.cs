using FluentValidation;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Users.RequestModels;

public class UserRequest
{
    /// <summary>
    /// Optional id for the new user. Omit it to have one generated; an all-zero id is rejected.
    /// </summary>
    public Guid? Id { get; set; }

    /// <summary>
    /// The user's display name. At most 200 characters.
    /// </summary>
    [DocumentedAsRequired]
    public string Name { get; set; } = null!;

    [DocumentedAsRequired]
    public string Email { get; set; } = null!;

    [DocumentedAsRequired]
    public string Password { get; set; } = null!;

    /// <summary>
    /// The band the new user joins. Required: the user is created with a <c>Musikant</c> membership in this band, so
    /// no user exists without an affiliation.
    /// </summary>
    [DocumentedAsRequired]
    public Guid? BandId { get; set; }

    public class Validator : AbstractValidator<UserRequest>
    {
        public Validator()
        {
            // EF would replace an empty user id with a generated one, leaving the membership on the empty id.
            RuleFor(r => r.Id)
                .NotEqual(Guid.Empty).WithMessage("id cannot be empty. Omit it to have one generated.");
            RuleFor(r => r.Name)
                .NotEmpty().WithMessage("Name is required.")
                .MaximumLength(ApplicationUser.NameMaxLength).WithMessage($"User name cannot be longer than {ApplicationUser.NameMaxLength} characters");
            // The Identity e-mail and user name columns are nvarchar(256), and Identity does not check the length.
            RuleFor(r => r.Email)
                .NotEmpty().WithMessage("Email is required.")
                .MaximumLength(256);
            // NotNull, not NotEmpty: an empty password is left to Identity, which reports the failed requirements.
            RuleFor(r => r.Password)
                .NotNull().WithMessage("Password is required.");
            RuleFor(r => r.BandId)
                .NotEmpty().WithMessage("The band the user joins (bandId) is required.");
        }
    }
}
