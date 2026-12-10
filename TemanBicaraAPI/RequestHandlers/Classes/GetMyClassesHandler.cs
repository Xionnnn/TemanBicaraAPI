using MediatR;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class GetMyClassesHandler(TemanBicaraDbContext db)
    : IRequestHandler<GetMyClassesRequest, IReadOnlyList<ClassSummaryDto>>
{
    public async Task<IReadOnlyList<ClassSummaryDto>> Handle(GetMyClassesRequest request, CancellationToken ct)
    {
        var role = await ClassAccess.GetRole(db, request.UserId, ct);
        var classes = db.ClassRooms.AsNoTracking();
        classes = role == "Teacher"
            ? classes.Where(room => room.ClassRoomsTeachers.Any(member => member.Teachersid == request.UserId))
            : classes.Where(room => room.ClassRoomsStudents.Any(member => member.Studentid == request.UserId));
        var summaries = await classes.OrderBy(room => room.ClassName).ThenBy(room => room.Id)
            .Select(room => new ClassSummaryDto(room.Id, room.ClassName, room.ClassRoomsStudents.Count, room.CreatedAt))
            .ToListAsync(ct);
        return summaries.Select(summary => summary with
        {
            CreatedAt = DateTime.SpecifyKind(summary.CreatedAt, DateTimeKind.Utc)
        }).ToArray();
    }
}
