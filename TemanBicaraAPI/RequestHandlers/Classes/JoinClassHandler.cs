using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class JoinClassHandler(TemanBicaraDbContext db, TimeProvider time)
    : IRequestHandler<JoinClassRequest, ClassSummaryDto>
{
    public async Task<ClassSummaryDto> Handle(JoinClassRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireRole(db, request.UserId, "Student", ct);
        var input = ClassJoinCodes.Normalize(request.Code);
        var classId = await db.ClassJoinCodes.AsNoTracking().Where(value => value.Code == input)
            .Select(value => (long?)value.ClassRoomsid).SingleOrDefaultAsync(ct);
        if (classId is null) throw InvalidCode();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rooms = await db.ClassRooms.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms WHERE id = {classId.Value} FOR UPDATE")
            .AsNoTracking().ToListAsync(ct);
        if (rooms.Count == 0) throw InvalidCode();

        // Recheck after the class lock: a teacher may have replaced the code while this request waited.
        var code = await db.ClassJoinCodes.AsNoTracking().SingleOrDefaultAsync(value => value.ClassRoomsid == classId.Value, ct);
        var teachers = await db.ClassRoomsTeachers.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms_teachers WHERE class_roomsid = {classId.Value} FOR SHARE")
            .AsNoTracking().ToListAsync(ct);
        var now = time.GetUtcNow();
        if (code is null || code.Code != input || code.ExpiresAt <= now || teachers.Count != 1) throw InvalidCode();

        var joinedAt = new NpgsqlParameter("joined_at", NpgsqlDbType.Timestamp)
        {
            Value = DateTime.SpecifyKind(now.UtcDateTime, DateTimeKind.Unspecified)
        };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.class_rooms_students (class_roomsid, studentid, joined_at)
            VALUES ({classId.Value}, {request.UserId}, {joinedAt})
            ON CONFLICT (class_roomsid, studentid) DO NOTHING
            """, ct);
        var count = await db.ClassRoomsStudents.CountAsync(member => member.ClassRoomsid == classId.Value, ct);
        await transaction.CommitAsync(ct);
        return new(classId.Value, rooms[0].ClassName, count);
    }

    private static ApiProblem InvalidCode() =>
        new(400, new("invalid_class_code", "Kode kelas tidak berlaku. Minta kode yang masih aktif kepada guru."));
}
