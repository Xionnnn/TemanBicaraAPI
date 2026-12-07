using FluentValidation;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class LeaveClassValidator : AbstractValidator<LeaveClassRequest>
{
    public LeaveClassValidator()
    {
        RuleFor(request => request.ClassId).GreaterThan(0);
    }
}
