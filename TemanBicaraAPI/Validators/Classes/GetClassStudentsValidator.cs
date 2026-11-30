using FluentValidation;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class GetClassStudentsValidator : AbstractValidator<GetClassStudentsRequest>
{
    public GetClassStudentsValidator()
    {
        RuleFor(request => request.ClassId).GreaterThan(0);
    }
}
