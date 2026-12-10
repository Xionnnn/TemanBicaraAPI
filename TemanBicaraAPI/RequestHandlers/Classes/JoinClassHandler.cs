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

public sealed class JoinClassHandler(TemanBicaraDbContext db, TimeProvider time, ClassJoinCodeStore codes)
    : IRequestHandler<JoinClassRequest, ClassSummaryDto>
{
    public async Task<ClassSummaryDto> Handle(JoinClassRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireRole(db, request.UserId, "Student", ct);
        var input = ClassJoinCodes.Normalize(request.Code);
        var candidate = codes.Find(input);
        if (candidate is null) throw InvalidCode();
        var classId = candidate.ClassId;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rooms = await db.ClassRooms.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms WHERE id = {classId} FOR UPDATE")
            .AsNoTracking().ToListAsync(ct);
        if (rooms.Count == 0) { codes.Remove(classId); throw InvalidCode(); }

        var teachers = await db.ClassRoomsTeachers.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms_teachers WHERE class_roomsid = {classId} FOR SHARE")
            .AsNoTracking().ToListAsync(ct);
        // Replacement, expiry and ownership may change while this request waits for the class lock.
        var code = codes.Find(input);
        if (code is null || code.ClassId != classId || teachers.Count != 1 || code.TeacherId != teachers[0].Teachersid)
            throw InvalidCode();
        var now = time.GetUtcNow();
        var joinedAt = new NpgsqlParameter("joined_at", NpgsqlDbType.Timestamp)
        {
            Value = DateTime.SpecifyKind(now.UtcDateTime, DateTimeKind.Unspecified)
        };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.class_rooms_students (class_roomsid, studentid, joined_at)
            VALUES ({classId}, {request.UserId}, {joinedAt})
            ON CONFLICT (class_roomsid, studentid) DO NOTHING
            """, ct);
        var count = await db.ClassRoomsStudents.CountAsync(member => member.ClassRoomsid == classId, ct);
        await transaction.CommitAsync(ct);
        return new(classId, rooms[0].ClassName, count, DateTime.SpecifyKind(rooms[0].CreatedAt, DateTimeKind.Utc));
    }

    private static ApiProblem InvalidCode() =>
        new(400, new("invalid_class_code", "Kode kelas tidak berlaku. Minta kode yang masih aktif kepada guru."));
}
