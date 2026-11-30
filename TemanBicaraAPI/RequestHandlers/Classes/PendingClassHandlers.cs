using MediatR;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Contracts.ResponseModels.Common;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class DeleteClassHandler(TemanBicaraDbContext db) : IRequestHandler<DeleteClassRequest, ApiError>
{
    public async Task<ApiError> Handle(DeleteClassRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireTeacherClass(db, request.UserId, request.ClassId, ct);
        return PendingContract.Error("penghapusan kelas");
    }
}

public sealed class CreateClassJoinCodeHandler(TemanBicaraDbContext db) : IRequestHandler<CreateClassJoinCodeRequest, ApiError>
{
    public async Task<ApiError> Handle(CreateClassJoinCodeRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireTeacherClass(db, request.UserId, request.ClassId, ct);
        return PendingContract.Error("kode kelas");
    }
}

public sealed class JoinClassHandler(TemanBicaraDbContext db) : IRequestHandler<JoinClassRequest, ApiError>
{
    public async Task<ApiError> Handle(JoinClassRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireRole(db, request.UserId, "Student", ct);
        return PendingContract.Error("bergabung kelas");
    }
}

public sealed class GetClassActivitySummaryHandler(TemanBicaraDbContext db) : IRequestHandler<GetClassActivitySummaryRequest, ApiError>
{
    public async Task<ApiError> Handle(GetClassActivitySummaryRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireTeacherClass(db, request.UserId, request.ClassId, ct);
        return PendingContract.Error("laporan penggunaan kelas");
    }
}
