using System.Text.Json;
using MediatR;

namespace TemanBicaraAPI.Contracts.RequestModels.Sync;

public sealed record SubmitSyncBatchRequest(Guid UserId, JsonElement? Payload) : IRequest;
