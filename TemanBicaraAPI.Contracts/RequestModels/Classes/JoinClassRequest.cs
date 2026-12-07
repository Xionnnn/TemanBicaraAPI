using MediatR;
using TemanBicaraAPI.Contracts.DTOs.Classes;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record JoinClassBody(string? Code);
public sealed record JoinClassRequest(Guid UserId, string? Code) : IRequest<ClassSummaryDto>;
