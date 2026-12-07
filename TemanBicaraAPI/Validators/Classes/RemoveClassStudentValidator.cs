using FluentValidation;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class RemoveClassStudentValidator : AbstractValidator<RemoveClassStudentRequest>
{
    public RemoveClassStudentValidator()
    {
        RuleFor(request => request.ClassId).GreaterThan(0);
        RuleFor(request => request.StudentId).NotEmpty();
    }
}
