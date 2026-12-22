using FluentValidation;
using SheetMusic.Api.Configuration;
using System;

namespace SheetMusic.Api.Users.RequestModels;

public class AddMemberRequest
{
    /// <summary>
    /// The e-mail address of an existing account.
    /// </summary>
    public string? Email { get; set; }

    /// <summary>
    /// The id of an existing account (#581). Give either <see cref="Email"/> or <see cref="UserId"/>, not both.
    /// </summary>
    public Guid? UserId { get; set; }

    /// <summary>
    /// The band in the caller's organization the account joins as <c>Musikant</c>.
    /// </summary>
    [DocumentedAsRequired]
    public Guid? BandId { get; set; }

    public class Validator : AbstractValidator<AddMemberRequest>
    {
        public Validator()
        {
            RuleFor(r => r).Must(r => string.IsNullOrEmpty(r.Email) != (r.UserId is null))
                .WithName("Email").WithMessage("Give either an e-mail or a user id, not both.");
            RuleFor(r => r.Email).EmailAddress().When(r => !string.IsNullOrEmpty(r.Email));
            RuleFor(r => r.UserId).NotEqual(Guid.Empty).When(r => r.UserId is not null);
            RuleFor(r => r.BandId).NotEmpty().WithMessage("A band is required.");
        }
    }
}
