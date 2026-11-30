using MediatR;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Contracts.RequestModels.Sync;
using TemanBicaraAPI.Contracts.ResponseModels.Common;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Sync;

public sealed class SubmitSyncBatchHandler(TemanBicaraDbContext db) : IRequestHandler<SubmitSyncBatchRequest, ApiError>
{
    public async Task<ApiError> Handle(SubmitSyncBatchRequest request, CancellationToken ct)
    {
        await ClassAccess.GetRole(db, request.UserId, ct);
        return PendingContract.Error("sinkronisasi batch");
    }
}
