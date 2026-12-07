using FluentValidation;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;

namespace TemanBicaraAPI.Validators.Classes;

public sealed class JoinClassValidator : AbstractValidator<JoinClassRequest>
{
    public JoinClassValidator()
    {
        RuleFor(request => request.Code)
            .Must(code => code is { Length: <= 64 } && ClassJoinCodes.IsValid(ClassJoinCodes.Normalize(code)))
            .WithMessage("Masukkan kode kelas 8 karakter yang diberikan guru.");
    }
}
