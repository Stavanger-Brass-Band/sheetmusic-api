using FluentValidation;
using System;

namespace SheetMusic.Api.Users.RequestModels;

public class UpdateUserRequest
{
    public string Name { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;

    public class Validator : AbstractValidator<UpdateUserRequest>
    {
        public Validator()
        {
            // The Identity e-mail and user name columns are nvarchar(256), and Identity does not check the length.
            RuleFor(r => r.Email).MaximumLength(256);
        }
    }
}
