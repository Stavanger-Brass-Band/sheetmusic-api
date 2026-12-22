using FluentValidation;
using SheetMusic.Api.Configuration;

namespace SheetMusic.Api.Users.RequestModels;

public class ForgotPasswordRequest
{
    [DocumentedAsRequired]
    public string Email { get; set; } = null!;

    public class Validator : AbstractValidator<ForgotPasswordRequest>
    {
        public Validator()
        {
            RuleFor(r => r.Email).NotEmpty().EmailAddress().WithMessage("A valid email address is required.");
        }
    }
}
