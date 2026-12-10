using MediatR;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class CreateClassHandler(TemanBicaraDbContext db)
    : IRequestHandler<CreateClassRequest, ClassSummaryDto>
{
    public async Task<ClassSummaryDto> Handle(CreateClassRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireRole(db, request.UserId, "Teacher", ct);
        var room = new ClassRoom { ClassName = request.ClassName.Trim() };
        room.ClassRoomsTeachers.Add(new ClassRoomsTeacher { Teachersid = request.UserId });
        db.ClassRooms.Add(room);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
            { SqlState: "23505", ConstraintName: "class_rooms_class_name_key" })
        {
            throw new ApiProblem(409, new("class_name_exists", "Nama kelas sudah digunakan."));
        }
        return new ClassSummaryDto(room.Id, room.ClassName, 0, DateTime.SpecifyKind(room.CreatedAt, DateTimeKind.Utc));
    }
}
