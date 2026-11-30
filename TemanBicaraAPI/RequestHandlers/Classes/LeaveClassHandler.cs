using MediatR;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Classes;

public sealed class LeaveClassHandler(TemanBicaraDbContext db) : IRequestHandler<LeaveClassRequest>
{
    public async Task Handle(LeaveClassRequest request, CancellationToken ct)
    {
        await ClassAccess.RequireRole(db, request.UserId, "Student", ct);
        await db.ClassRoomsStudents.Where(member => member.ClassRoomsid == request.ClassId
            && member.Studentid == request.UserId).ExecuteDeleteAsync(ct);
    }
}
