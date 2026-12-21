using FluentValidation;
using System;

namespace SheetMusic.Api.Users.RequestModels;

public class AddMemberRequest
{
    /// <summary>
    /// The e-mail address of an existing account.
    /// </summary>
    public string Email { get; set; } = null!;

    /// <summary>
    /// The band in the caller's organization the account joins as <c>Musikant</c>.
    /// </summary>
    public Guid? BandId { get; set; }

    public class Validator : AbstractValidator<AddMemberRequest>
    {
        public Validator()
        {
            RuleFor(r => r.Email).NotEmpty().EmailAddress();
            RuleFor(r => r.BandId).NotEmpty().WithMessage("A band is required.");
        }
    }
}
