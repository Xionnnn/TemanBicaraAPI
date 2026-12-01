using MediatR;
using TemanBicaraAPI.Contracts.DTOs.Classes;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record GetClassActivitySummaryRequest(Guid UserId, long ClassId) : IRequest<ClassActivitySummaryDto>;
