using FluentValidation;
using System;

namespace SheetMusic.Api.Organizations.RequestModels;

public class AppointFirstAdminRequest
{
    /// <summary>
    /// The e-mail address of an existing account.
    /// </summary>
    public string? Email { get; set; }

    /// <summary>
    /// The id of an existing account. Give either <see cref="Email"/> or <see cref="UserId"/>, not both.
    /// </summary>
    public Guid? UserId { get; set; }

    public class Validator : AbstractValidator<AppointFirstAdminRequest>
    {
        public Validator()
        {
            RuleFor(r => r).Must(r => string.IsNullOrEmpty(r.Email) != (r.UserId is null))
                .WithName("Email").WithMessage("Give either an e-mail or a user id, not both.");
            RuleFor(r => r.Email).EmailAddress().When(r => !string.IsNullOrEmpty(r.Email));
            RuleFor(r => r.UserId).NotEqual(Guid.Empty).When(r => r.UserId is not null);
        }
    }
}
