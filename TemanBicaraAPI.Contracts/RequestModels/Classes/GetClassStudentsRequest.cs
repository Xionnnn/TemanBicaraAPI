using MediatR;
using TemanBicaraAPI.Contracts.DTOs.Classes;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record GetClassStudentsRequest(Guid UserId, long ClassId) : IRequest<IReadOnlyList<ClassStudentDto>>;
