using System.Text.Json;
using MediatR;
using TemanBicaraAPI.Contracts.ResponseModels.Common;

namespace TemanBicaraAPI.Contracts.RequestModels.Sync;

public sealed record SubmitSyncBatchRequest(Guid UserId, JsonElement? Payload) : IRequest<ApiError>;
