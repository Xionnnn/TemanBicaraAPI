using MediatR;
using TemanBicaraAPI.Contracts.DTOs.Classes;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record GetMyClassesRequest(Guid UserId) : IRequest<IReadOnlyList<ClassSummaryDto>>;
