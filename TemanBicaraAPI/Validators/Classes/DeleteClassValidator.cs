using FluentValidation;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class DeleteClassValidator : AbstractValidator<DeleteClassRequest>
{
    public DeleteClassValidator() { RuleFor(request => request.ClassId).GreaterThan(0); }
}
