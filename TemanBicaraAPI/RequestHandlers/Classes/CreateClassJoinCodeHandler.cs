using MediatR;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class CreateClassJoinCodeHandler(TemanBicaraDbContext db, TimeProvider time, ClassJoinCodeStore codes)
    : IRequestHandler<CreateClassJoinCodeRequest, ClassJoinCodeDto>
{
    public async Task<ClassJoinCodeDto> Handle(CreateClassJoinCodeRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireRole(db, request.UserId, "Teacher", ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rooms = await db.ClassRooms.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms WHERE id = {request.ClassId} FOR UPDATE")
            .AsNoTracking().ToListAsync(ct);
        if (rooms.Count == 0) throw ClassNotFound();
        var teachers = await db.ClassRoomsTeachers.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms_teachers WHERE class_roomsid = {request.ClassId} FOR UPDATE")
            .AsNoTracking().ToListAsync(ct);
        if (!teachers.Any(teacher => teacher.Teachersid == request.UserId)) throw ClassNotFound();
        if (teachers.Count != 1)
            throw new ApiProblem(409, new("class_teacher_conflict", "Data guru kelas tidak sesuai. Hubungi pengelola."));

        var code = codes.GetOrCreate(request.ClassId, request.UserId, request.Regenerate);
        await transaction.CommitAsync(ct);
        return new(request.ClassId, code.Code, code.ExpiresAt, time.GetUtcNow());
    }

    private static ApiProblem ClassNotFound() =>
        new(404, new("class_not_found", "Kelas tidak ditemukan atau tidak dapat diakses."));
}
