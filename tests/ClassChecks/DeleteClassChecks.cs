using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.ResponseModels.Common;
using TemanBicaraAPI.Entities;

static class DeleteClassChecks
{
    public static async Task<int> Run(HttpClient http, TemanBicaraDbContext db, User teacher, User otherTeacher,
        User student, User otherStudent, Action<User?> asUser, Func<Task<string>> snapshot, TimeProvider time)
    {
        var assertions = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            assertions++;
        }
        async Task Status(HttpStatusCode status, HttpResponseMessage response, string message)
        {
            using (response)
                Check(response.StatusCode == status, message + ": " + await response.Content.ReadAsStringAsync());
        }
        async Task<ClassRoom> Room(string name)
        {
            var room = new ClassRoom { ClassName = name };
            room.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
            room.ClassRoomsStudents.Add(new() { Studentid = student.Id });
            room.ClassRoomsStudents.Add(new() { Studentid = otherStudent.Id });
            db.ClassRooms.Add(room);
            await db.SaveChangesAsync();
            var now = time.GetUtcNow();
            db.ClassJoinCodes.Add(new() { ClassRoomsid = room.Id, Code = ClassJoinCodes.Generate(),
                IssuedAt = now, ExpiresAt = now.AddMinutes(10) });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return room;
        }

        var target = await Room("Delete populated class");
        var beforeDenied = await snapshot();
        asUser(null);
        await Status(HttpStatusCode.Unauthorized, await http.DeleteAsync($"/classes/{target.Id}"), "Anonymous deletion");
        asUser(student);
        await Status(HttpStatusCode.Forbidden, await http.DeleteAsync($"/classes/{target.Id}"), "Student deletion");
        asUser(otherTeacher);
        using (var denied = await http.DeleteAsync($"/classes/{target.Id}"))
        {
            Check(denied.StatusCode == HttpStatusCode.NotFound, "Another teacher deleted the class");
            Check((await denied.Content.ReadFromJsonAsync<ApiError>())?.Code == "class_not_found", "Ownership error contract");
        }
        asUser(teacher);
        await Status(HttpStatusCode.BadRequest, await http.DeleteAsync("/classes/0"), "Zero class ID");
        await Status(HttpStatusCode.BadRequest, await http.DeleteAsync("/classes/-1"), "Negative class ID");
        await Status(HttpStatusCode.NotFound, await http.DeleteAsync("/classes/9223372036854775807"), "Missing class");
        Check(await snapshot() == beforeDenied, "Rejected deletion changed stored data");

        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE public.class_rooms_students DROP CONSTRAINT class_rooms_students_class_roomsid_fkey;
            ALTER TABLE public.class_rooms_students ADD CONSTRAINT class_rooms_students_class_roomsid_fkey
                FOREIGN KEY (class_roomsid) REFERENCES public.class_rooms(id) ON DELETE NO ACTION;
            ALTER TABLE public.class_rooms_teachers DROP CONSTRAINT class_rooms_teachers_class_roomsid_fkey;
            ALTER TABLE public.class_rooms_teachers ADD CONSTRAINT class_rooms_teachers_class_roomsid_fkey
                FOREIGN KEY (class_roomsid) REFERENCES public.class_rooms(id) ON DELETE NO ACTION;
            """);

        var users = await db.Users.CountAsync();
        var assets = await db.Assets.CountAsync();
        var sessions = await db.Sessions.CountAsync();
        var events = await db.EventLogs.CountAsync();
        var otherMemberships = await db.ClassRoomsStudents.Where(m => m.ClassRoomsid != target.Id).CountAsync();
        using (var deleted = await http.DeleteAsync($"/classes/{target.Id}?userId={otherTeacher.Id}"))
        {
            Check(deleted.StatusCode == HttpStatusCode.NoContent, "Owner deletion did not return 204");
            Check((await deleted.Content.ReadAsByteArrayAsync()).Length == 0, "Deletion must have no response body");
        }
        Check(!await db.ClassRooms.AnyAsync(c => c.Id == target.Id), "Class remains");
        Check(!await db.ClassRoomsTeachers.AnyAsync(m => m.ClassRoomsid == target.Id), "Teacher membership remains");
        Check(!await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == target.Id), "Student memberships remain");
        Check(!await db.ClassJoinCodes.AnyAsync(c => c.ClassRoomsid == target.Id), "Join code remains after class deletion");
        Check(await db.Users.CountAsync() == users && await db.Assets.CountAsync() == assets
            && await db.Sessions.CountAsync() == sessions && await db.EventLogs.CountAsync() == events,
            "Class deletion removed accounts, assets, sessions, or events");
        Check(await db.ClassRoomsStudents.CountAsync() == otherMemberships, "Other class memberships changed");
        Check(!(await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Any(c => c.Id == target.Id), "Deleted class still listed for teacher");
        asUser(student);
        Check(!(await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Any(c => c.Id == target.Id), "Deleted class still listed for student");
        asUser(teacher);
        await Status(HttpStatusCode.NotFound, await http.DeleteAsync($"/classes/{target.Id}"), "Repeated deletion");

        var rollback = await Room("Delete rollback class");
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_test_class_delete() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF OLD.class_name = 'Delete rollback class' THEN RAISE EXCEPTION 'Test delete failure'; END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER reject_test_class_delete BEFORE DELETE ON public.class_rooms
                FOR EACH ROW EXECUTE FUNCTION reject_test_class_delete();
            """);
        var beforeFailure = await snapshot();
        await Status(HttpStatusCode.ServiceUnavailable, await http.DeleteAsync($"/classes/{rollback.Id}"), "Injected parent deletion failure");
        Check(await snapshot() == beforeFailure, "Failed deletion did not roll back class and memberships");
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_test_class_delete ON public.class_rooms; DROP FUNCTION reject_test_class_delete();");
        await Status(HttpStatusCode.NoContent, await http.DeleteAsync($"/classes/{rollback.Id}"), "Deletion after recovery");

        var concurrent = await Room("Concurrent class deletion");
        var deletions = await Task.WhenAll(http.DeleteAsync($"/classes/{concurrent.Id}"), http.DeleteAsync($"/classes/{concurrent.Id}"));
        Check(deletions.Count(r => r.StatusCode == HttpStatusCode.NoContent) == 1
            && deletions.Count(r => r.StatusCode == HttpStatusCode.NotFound) == 1, "Concurrent deletion must commit once");
        foreach (var response in deletions) response.Dispose();
        Check(!await db.ClassRooms.AnyAsync(c => c.Id == concurrent.Id)
            && !await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == concurrent.Id), "Concurrent deletion left data behind");

        var reassigned = await Room("Reassigned before deletion");
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.ClassRoomsTeachers.Where(m => m.ClassRoomsid == reassigned.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Teachersid, otherTeacher.Id));
            var deletion = http.DeleteAsync($"/classes/{reassigned.Id}");
            await using var observer = new NpgsqlConnection(db.Database.GetConnectionString());
            await observer.OpenAsync();
            var blocked = false;
            for (var attempt = 0; attempt < 100 && !deletion.IsCompleted; attempt++)
            {
                await using var command = new NpgsqlCommand("""
                    SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname=current_database()
                        AND wait_event_type='Lock' AND query LIKE '%class_rooms_teachers%')
                    """, observer);
                if ((bool)(await command.ExecuteScalarAsync())!) { blocked = true; break; }
                await Task.Delay(25);
            }
            Check(blocked, "Deletion did not wait for the ownership change");
            await transaction.CommitAsync();
            await Status(HttpStatusCode.NotFound, await deletion, "Stale owner deletion");
        }
        Check(await db.ClassRooms.AnyAsync(c => c.Id == reassigned.Id)
            && await db.ClassRoomsTeachers.AnyAsync(m => m.ClassRoomsid == reassigned.Id && m.Teachersid == otherTeacher.Id),
            "Ownership race deleted the new teacher's class");
        asUser(otherTeacher);
        await Status(HttpStatusCode.NoContent, await http.DeleteAsync($"/classes/{reassigned.Id}"), "Current owner deletion");

        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "TemanBicaraAPI.slnx"))) repository = repository.Parent;
        if (repository is null) throw new Exception("Migration source not found");
        var migration = await File.ReadAllTextAsync(Path.Combine(repository.FullName, "TemanBicaraAPI.MobileAPI", "Database", "003-single-class-teacher.sql"));
        var legacy = await Room("Legacy ambiguous ownership");
        await db.Database.ExecuteSqlRawAsync("DROP INDEX public.class_rooms_teachers_one_teacher_per_class");
        db.ClassRoomsTeachers.Add(new() { ClassRoomsid = legacy.Id, Teachersid = otherTeacher.Id });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var beforeLegacy = await snapshot();
        asUser(teacher);
        await Status(HttpStatusCode.Conflict, await http.PostAsJsonAsync($"/classes/{legacy.Id}/join-code", new { regenerate = true }), "Ambiguous ownership code issuance");
        await Status(HttpStatusCode.Conflict, await http.GetAsync($"/classes/{legacy.Id}/activity-summary"), "Ambiguous ownership activity report");
        var legacyCode = await db.ClassJoinCodes.Where(c => c.ClassRoomsid == legacy.Id).Select(c => c.Code).SingleAsync();
        asUser(student);
        await Status(HttpStatusCode.BadRequest, await http.PostAsJsonAsync("/me/classes/join", new { code = legacyCode }), "Ambiguous ownership join");
        asUser(teacher);
        using (var conflict = await http.DeleteAsync($"/classes/{legacy.Id}"))
        {
            Check(conflict.StatusCode == HttpStatusCode.Conflict, "Ambiguous legacy class was deleted");
            Check((await conflict.Content.ReadFromJsonAsync<ApiError>())?.Code == "class_teacher_conflict", "Ownership conflict contract");
        }
        Check(await snapshot() == beforeLegacy, "Legacy conflict changed data");
        await using (var connection = new NpgsqlConnection(db.Database.GetConnectionString()))
        {
            await connection.OpenAsync();
            try
            {
                await using var command = new NpgsqlCommand(migration, connection);
                await command.ExecuteNonQueryAsync();
                throw new Exception("Migration chose an owner for conflicting data");
            }
            catch (PostgresException error) when (error.SqlState == "23505")
            {
                await using var command = new NpgsqlCommand("ROLLBACK", connection);
                await command.ExecuteNonQueryAsync();
                Check(await snapshot() == beforeLegacy, "Rejected migration changed existing data");
            }
        }
        await db.ClassRoomsTeachers.Where(m => m.ClassRoomsid == legacy.Id && m.Teachersid == otherTeacher.Id).ExecuteDeleteAsync();
        var beforeMigration = await snapshot();
        await db.Database.ExecuteSqlRawAsync(migration);
        await db.Database.ExecuteSqlRawAsync(migration);
        Check(await snapshot() == beforeMigration, "Ownership migration changed existing data");
        db.ClassRoomsTeachers.Add(new() { ClassRoomsid = legacy.Id, Teachersid = otherTeacher.Id });
        try { await db.SaveChangesAsync(); throw new Exception("Migrated schema allows multiple teachers"); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: "23505", ConstraintName: "class_rooms_teachers_one_teacher_per_class" })
        {
            Check(true, "Migrated schema enforces single ownership");
        }
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("""
            DROP INDEX public.class_rooms_teachers_one_teacher_per_class;
            CREATE INDEX class_rooms_teachers_one_teacher_per_class ON public.class_rooms_teachers (teachersid);
            """);
        var beforeWrongIndex = await snapshot();
        await using (var connection = new NpgsqlConnection(db.Database.GetConnectionString()))
        {
            await connection.OpenAsync();
            try
            {
                await using var command = new NpgsqlCommand(migration, connection);
                await command.ExecuteNonQueryAsync();
                throw new Exception("Migration accepted an incorrectly defined ownership index");
            }
            catch (PostgresException error) when (error.SqlState == "P0001")
            {
                await using var command = new NpgsqlCommand("ROLLBACK", connection);
                await command.ExecuteNonQueryAsync();
                Check(await snapshot() == beforeWrongIndex, "Index validation changed stored data");
            }
        }
        await db.Database.ExecuteSqlRawAsync("DROP INDEX public.class_rooms_teachers_one_teacher_per_class");
        await db.Database.ExecuteSqlRawAsync(migration);
        await Status(HttpStatusCode.NoContent, await http.DeleteAsync($"/classes/{legacy.Id}"), "Deletion after explicit fixture ownership resolution");
        Console.WriteLine($"PASS: DELETE /classes/{{classId}} and ownership migration ({assertions} assertions).");
        return assertions;
    }
}
