using MediatR;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record LeaveClassRequest(Guid UserId, long ClassId) : IRequest;
