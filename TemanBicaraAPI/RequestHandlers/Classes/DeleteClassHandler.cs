using MediatR;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class DeleteClassHandler(TemanBicaraDbContext db, ClassJoinCodeStore codes) : IRequestHandler<DeleteClassRequest>
{
    public async Task Handle(DeleteClassRequest request, CancellationToken ct)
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
            throw new ApiProblem(409, new("class_teacher_conflict",
                "Data guru kelas tidak sesuai. Hubungi pengelola sebelum menghapus kelas."));

        await db.ClassRoomsStudents.Where(member => member.ClassRoomsid == request.ClassId).ExecuteDeleteAsync(ct);
        await db.ClassRoomsTeachers.Where(member => member.ClassRoomsid == request.ClassId).ExecuteDeleteAsync(ct);
        if (await db.ClassRooms.Where(room => room.Id == request.ClassId).ExecuteDeleteAsync(ct) != 1)
            throw ClassNotFound();
        await transaction.CommitAsync(ct);
        codes.Remove(request.ClassId);
    }

    private static ApiProblem ClassNotFound() =>
        new(404, new("class_not_found", "Kelas tidak ditemukan atau tidak dapat diakses."));
}
