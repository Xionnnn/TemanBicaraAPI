using MediatR;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class RemoveClassStudentHandler(TemanBicaraDbContext db)
    : IRequestHandler<RemoveClassStudentRequest>
{
    public async Task Handle(RemoveClassStudentRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireTeacherClass(db, request.UserId, request.ClassId, ct);
        var removed = await db.ClassRoomsStudents.Where(member => member.ClassRoomsid == request.ClassId
            && member.Studentid == request.StudentId
            && db.ClassRoomsTeachers.Any(teacher => teacher.ClassRoomsid == member.ClassRoomsid
                && teacher.Teachersid == request.UserId)).ExecuteDeleteAsync(ct);
        if (removed == 0)
            await ClassAccess.RequireTeacherClass(db, request.UserId, request.ClassId, ct);
    }
}
