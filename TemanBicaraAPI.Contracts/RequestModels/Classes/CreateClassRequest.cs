using MediatR;
using TemanBicaraAPI.Contracts.DTOs.Classes;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record CreateClassBody(string ClassName);
public sealed record CreateClassRequest(Guid UserId, string ClassName) : IRequest<ClassSummaryDto>;
