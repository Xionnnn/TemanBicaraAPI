using MediatR;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record RemoveClassStudentRequest(Guid UserId, long ClassId, Guid StudentId) : IRequest;
