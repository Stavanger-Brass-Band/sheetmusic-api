using FluentValidation;
using SheetMusic.Api.Configuration;
using System;

namespace SheetMusic.Api.Users.RequestModels;

public class UserRequest
{
    public Guid? Id { get; set; }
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
            RuleFor(r => r.BandId)
                .NotEmpty().WithMessage("The band the user joins (bandId) is required.");
        }
    }
}
