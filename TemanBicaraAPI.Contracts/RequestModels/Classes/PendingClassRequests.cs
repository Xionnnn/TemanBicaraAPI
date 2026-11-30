using MediatR;
using System.Text.Json;
using TemanBicaraAPI.Contracts.ResponseModels.Common;

namespace TemanBicaraAPI.Contracts.RequestModels.Classes;

public sealed record DeleteClassRequest(Guid UserId, long ClassId) : IRequest<ApiError>;
public sealed record CreateClassJoinCodeRequest(Guid UserId, long ClassId) : IRequest<ApiError>;
public sealed record JoinClassRequest(Guid UserId, JsonElement? Payload) : IRequest<ApiError>;
public sealed record GetClassActivitySummaryRequest(Guid UserId, long ClassId) : IRequest<ApiError>;
