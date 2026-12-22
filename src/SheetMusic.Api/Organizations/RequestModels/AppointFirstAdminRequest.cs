using FluentValidation;
using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Organizations.RequestModels;

public class AppointFirstAdminRequest
{
    /// <summary>
    /// The e-mail address of an existing account, or of a person to invite (give <see cref="Name"/> too).
    /// </summary>
    public string? Email { get; set; }

    /// <summary>
    /// The id of an existing account. Give either <see cref="Email"/> or <see cref="UserId"/>, not both.
    /// </summary>
    public Guid? UserId { get; set; }

    /// <summary>
    /// The person's name. Required to invite an <see cref="Email"/> that has no account; otherwise ignored.
    /// </summary>
    public string? Name { get; set; }

    public class Validator : AbstractValidator<AppointFirstAdminRequest>
    {
        public Validator()
        {
            RuleFor(r => r).Must(r => string.IsNullOrEmpty(r.Email) != (r.UserId is null))
                .WithName("Email").WithMessage("Give either an e-mail or a user id, not both.");
            RuleFor(r => r.Email).EmailAddress().MaximumLength(256).When(r => !string.IsNullOrEmpty(r.Email));
            RuleFor(r => r.Name).MaximumLength(ApplicationUser.NameMaxLength);
            RuleFor(r => r.UserId).NotEqual(Guid.Empty).When(r => r.UserId is not null);
        }
    }
}
