using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.Commons.Classes;

public static class ClassAccess
{
    public static async Task RequireTeacherClass(TemanBicaraDbContext db, Guid userId, long classId, CancellationToken ct)
    {
        await RequireRole(db, userId, "Teacher", ct);
        if (!await db.ClassRoomsTeachers.AnyAsync(member => member.ClassRoomsid == classId && member.Teachersid == userId, ct))
            throw new ApiProblem(404, new("class_not_found", "Kelas tidak ditemukan atau tidak dapat diakses."));
    }

    public static async Task RequireRole(TemanBicaraDbContext db, Guid userId, string role, CancellationToken ct)
    {
        if (await GetRole(db, userId, ct) != role)
            throw new ApiProblem(403, new("forbidden", "Akun ini tidak dapat melakukan tindakan tersebut."));
    }

    public static async Task<string> GetRole(TemanBicaraDbContext db, Guid userId, CancellationToken ct)
    {
        var role = await db.Users.AsNoTracking().Where(user => user.Id == userId)
            .Select(user => user.Roles.RoleName).SingleOrDefaultAsync(ct)
            ?? throw new ApiProblem(401, new("invalid_credential", "Silakan masuk kembali untuk mengakses layanan online."));
        if (role is not ("Teacher" or "Student"))
            throw new ApiProblem(403, new("forbidden", "Akun ini tidak dapat mengakses kelas."));
        return role;
    }
}
