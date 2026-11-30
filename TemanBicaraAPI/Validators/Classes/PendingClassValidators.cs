using FluentValidation;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class DeleteClassValidator : AbstractValidator<DeleteClassRequest>
{
    public DeleteClassValidator() { RuleFor(request => request.ClassId).GreaterThan(0); }
}

public sealed class CreateClassJoinCodeValidator : AbstractValidator<CreateClassJoinCodeRequest>
{
    public CreateClassJoinCodeValidator() { RuleFor(request => request.ClassId).GreaterThan(0); }
}

public sealed class GetClassActivitySummaryValidator : AbstractValidator<GetClassActivitySummaryRequest>
{
    public GetClassActivitySummaryValidator() { RuleFor(request => request.ClassId).GreaterThan(0); }
}
