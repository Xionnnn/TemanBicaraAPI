using FluentValidation;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class GetClassActivitySummaryValidator : AbstractValidator<GetClassActivitySummaryRequest>
{
    public GetClassActivitySummaryValidator() { RuleFor(request => request.ClassId).GreaterThan(0); }
}
