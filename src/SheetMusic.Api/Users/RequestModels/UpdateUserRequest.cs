using FluentValidation;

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
            // Null means "leave unchanged"; an explicit blank value is an error.
            RuleFor(r => r.Name)
                .NotEmpty().WithMessage("Name cannot be blank. Omit it to leave it unchanged.")
                .When(r => r.Name is not null);
            RuleFor(r => r.Email)
                .NotEmpty().WithMessage("Email cannot be blank. Omit it to leave it unchanged.")
                .When(r => r.Email is not null);
        }
    }
}
