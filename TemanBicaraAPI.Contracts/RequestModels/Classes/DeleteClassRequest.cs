using MediatR;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record DeleteClassRequest(Guid UserId, long ClassId) : IRequest;
