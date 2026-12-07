using FluentValidation;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class CreateClassValidator : AbstractValidator<CreateClassRequest>
{
    public CreateClassValidator()
    {
        RuleFor(request => request.ClassName).NotEmpty().MaximumLength(255);
    }
}
