using MediatR;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class GetClassStudentsHandler(TemanBicaraDbContext db)
    : IRequestHandler<GetClassStudentsRequest, IReadOnlyList<ClassStudentDto>>
{
    public async Task<IReadOnlyList<ClassStudentDto>> Handle(GetClassStudentsRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireTeacherClass(db, request.UserId, request.ClassId, ct);
        var students = await db.ClassRoomsStudents.AsNoTracking()
            .Where(member => member.ClassRoomsid == request.ClassId)
            .OrderBy(member => member.Student.UserName).ThenBy(member => member.Studentid)
            .Select(member => new ClassStudentDto(member.Studentid, member.Student.UserName, member.JoinedAt))
            .ToListAsync(ct);
        return students.Select(student => student with
        {
            JoinedAt = DateTime.SpecifyKind(student.JoinedAt, DateTimeKind.Utc)
        }).ToArray();
    }
}
