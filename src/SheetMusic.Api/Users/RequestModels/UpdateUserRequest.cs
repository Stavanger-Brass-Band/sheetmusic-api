using FluentValidation;
using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Users.RequestModels;

public class UpdateUserRequest
{
    /// <summary>
    /// The user's display name. At most 200 characters.
    /// </summary>
    public string Name { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;

    public class Validator : AbstractValidator<UpdateUserRequest>
    {
        public Validator()
        {
            RuleFor(r => r.Name)
                .MaximumLength(ApplicationUser.NameMaxLength).WithMessage($"User name cannot be longer than {ApplicationUser.NameMaxLength} characters");
            // The Identity e-mail and user name columns are nvarchar(256), and Identity does not check the length.
            RuleFor(r => r.Email).MaximumLength(256);
        }
    }
}
