using MediatR;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class GetClassActivitySummaryHandler(TemanBicaraDbContext db, TimeProvider time)
    : IRequestHandler<GetClassActivitySummaryRequest, ClassActivitySummaryDto>
{
    public const string Scope = "current_membership";

    public async Task<ClassActivitySummaryDto> Handle(GetClassActivitySummaryRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireRole(db, request.UserId, "Teacher", ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rooms = await db.ClassRooms.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms WHERE id = {request.ClassId} FOR SHARE")
            .AsNoTracking().ToListAsync(ct);
        if (rooms.Count == 0) throw ClassNotFound();
        var teachers = await db.ClassRoomsTeachers.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms_teachers WHERE class_roomsid = {request.ClassId} FOR SHARE")
            .AsNoTracking().ToListAsync(ct);
        if (!teachers.Any(member => member.Teachersid == request.UserId)) throw ClassNotFound();
        if (teachers.Count != 1)
            throw new ApiProblem(409, new("class_teacher_conflict", "Data guru kelas tidak sesuai. Hubungi pengelola."));

        var memberships = await db.ClassRoomsStudents.FromSqlInterpolated(
            $"SELECT * FROM public.class_rooms_students WHERE class_roomsid = {request.ClassId} FOR SHARE")
            .AsNoTracking().ToDictionaryAsync(member => member.Studentid, ct);
        var ids = memberships.Keys.ToArray();
        var students = await db.Users.AsNoTracking()
            .Where(user => ids.Contains(user.Id) && user.Roles.RoleName == "Student")
            .OrderBy(user => user.UserName).ThenBy(user => user.Id)
            .Select(user => new { user.Id, user.UserName }).ToListAsync(ct);
        var counts = students.ToDictionary(student => student.Id, _ => new MessageWordCounts());
        var asOf = time.GetUtcNow();
        var cutoff = DateTime.SpecifyKind(asOf.UtcDateTime, DateTimeKind.Unspecified);
        var activity = from entry in db.EventLogs.AsNoTracking()
                       join session in db.Sessions.AsNoTracking() on entry.Sessionsid equals session.Id
                       join member in db.ClassRoomsStudents.AsNoTracking() on session.Usersid equals member.Studentid
                       where member.ClassRoomsid == request.ClassId && entry.EventType == "message_completed"
                           && entry.CreatedAt >= member.JoinedAt && entry.CreatedAt <= cutoff
                       select new { session.Usersid, entry.Payload };
        await foreach (var entry in activity.AsAsyncEnumerable().WithCancellation(ct))
            if (counts.TryGetValue(entry.Usersid, out var words)) words.Add(entry.Payload);

        var summaries = students.Select(student =>
        {
            var words = counts[student.Id];
            return new StudentActivitySummaryDto(student.Id, student.UserName,
                new DateTimeOffset(DateTime.SpecifyKind(memberships[student.Id].JoinedAt, DateTimeKind.Utc)),
                words.MessageCount, words.TotalWords, words.IgnoredMessageCount, words.Words());
        }).ToArray();
        await transaction.CommitAsync(ct);
        return new(request.ClassId, rooms[0].ClassName, MessageWordCounts.Metric, Scope, asOf, summaries);
    }

    private static ApiProblem ClassNotFound() =>
        new(404, new("class_not_found", "Kelas tidak ditemukan atau tidak dapat diakses."));
}
