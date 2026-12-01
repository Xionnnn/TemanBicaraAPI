using MediatR;
using TemanBicaraAPI.Contracts.DTOs.Classes;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record CreateClassJoinCodeBody(bool Regenerate = false);
public sealed record CreateClassJoinCodeRequest(Guid UserId, long ClassId, bool Regenerate = false)
    : IRequest<ClassJoinCodeDto>;
