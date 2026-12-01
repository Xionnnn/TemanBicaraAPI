using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class CreateClassJoinCodeHandler(TemanBicaraDbContext db, TimeProvider time)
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

        var now = time.GetUtcNow();
        var code = await db.ClassJoinCodes.SingleOrDefaultAsync(value => value.ClassRoomsid == request.ClassId, ct);
        if (code is not null && code.ExpiresAt > now && !request.Regenerate)
        {
            await transaction.CommitAsync(ct);
            return new(request.ClassId, code.Code, code.ExpiresAt, now);
        }

        var previousCode = code?.Code;
        if (code is null)
        {
            code = new ClassJoinCode { ClassRoomsid = request.ClassId };
            db.ClassJoinCodes.Add(code);
        }
        code.IssuedAt = now;
        code.ExpiresAt = now.Add(ClassJoinCodes.Lifetime);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            do { code.Code = ClassJoinCodes.Generate(); } while (code.Code == previousCode);
            try
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return new(request.ClassId, code.Code, code.ExpiresAt, now);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "class_join_codes_code_key" })
            {
                // SaveChanges rolls back its savepoint, so the same transaction can retry a code collision.
            }
        }
        throw new ApiProblem(503, new("join_code_unavailable", "Kode kelas belum dapat dibuat. Silakan coba kembali."));
    }

    private static ApiProblem ClassNotFound() =>
        new(404, new("class_not_found", "Kelas tidak ditemukan atau tidak dapat diakses."));
}
