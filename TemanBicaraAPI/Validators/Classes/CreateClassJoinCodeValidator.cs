using FluentValidation;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class CreateClassJoinCodeValidator : AbstractValidator<CreateClassJoinCodeRequest>
{
    public CreateClassJoinCodeValidator() { RuleFor(request => request.ClassId).GreaterThan(0); }
}
