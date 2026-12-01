using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Entities;

static class ClassJoinCodeChecks
{
    public static async Task<int> Run(HttpClient http, TemanBicaraDbContext db, User teacher,
        User otherTeacher, User student, Action<User?> asUser, ClassTestClock clock)
    {
        var checks = 0;
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
        async Task Expect(HttpStatusCode status, HttpResponseMessage response, string message)
        {
            using (response) Check(response.StatusCode == status, message + ": " + await response.Content.ReadAsStringAsync());
        }
        async Task<ClassJoinCodeDto> Issue(string path, bool? regenerate = null)
        {
            using var response = regenerate is null ? await http.PostAsync(path, null)
                : await http.PostAsJsonAsync(path, new { regenerate });
            Check(response.StatusCode == HttpStatusCode.OK, "Issuance failed: " + await response.Content.ReadAsStringAsync());
            Check(response.Headers.CacheControl?.NoStore == true, "Join code response may be cached");
            return (await response.Content.ReadFromJsonAsync<ClassJoinCodeDto>())!;
        }
        var room = new ClassRoom { ClassName = "Join Code Checks" };
        room.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
        var otherRoom = new ClassRoom { ClassName = "Other Join Code Checks" };
        otherRoom.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
        db.ClassRooms.AddRange(room, otherRoom);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var path = $"/classes/{room.Id}/join-code";
        asUser(null);
        await Expect(HttpStatusCode.Unauthorized, await http.PostAsync(path, null), "Anonymous issuance");
        asUser(student);
        await Expect(HttpStatusCode.Forbidden, await http.PostAsync(path, null), "Student issuance");
        asUser(otherTeacher);
        await Expect(HttpStatusCode.NotFound, await http.PostAsJsonAsync(path, new { regenerate = true, userId = teacher.Id }), "Teacher spoofing ownership");
        asUser(teacher);
        await Expect(HttpStatusCode.BadRequest, await http.PostAsync("/classes/0/join-code", null), "Invalid class ID");
        await Expect(HttpStatusCode.NotFound, await http.PostAsync("/classes/9223372036854775807/join-code", null), "Missing class");
        Check(!await db.ClassJoinCodes.AnyAsync(), "Unauthorized issuance wrote a code");

        var first = await Issue(path);
        Check(first.ClassId == room.Id && ClassJoinCodes.IsValid(first.Code), "Code format/class");
        Check(first.ServerTime == clock.GetUtcNow() && first.ExpiresAt - first.ServerTime == TimeSpan.FromMinutes(10), "Initial ten-minute lifetime/server clock");
        Check(first.ExpiresAt.Offset == TimeSpan.Zero, "Expiry must use UTC");
        var stored = await db.ClassJoinCodes.AsNoTracking().SingleAsync(c => c.ClassRoomsid == room.Id);
        Check(stored.Code == first.Code && stored.ExpiresAt == first.ExpiresAt && stored.IssuedAt == first.ServerTime, "Code persistence");
        clock.Advance(TimeSpan.FromMinutes(2));
        var reused = await Issue(path);
        Check(reused.Code == first.Code && reused.ExpiresAt == first.ExpiresAt && reused.ServerTime == clock.GetUtcNow(), "Opening modal extends or replaces active code");
        var explicitReuse = await Issue(path, false);
        Check(explicitReuse.Code == first.Code && explicitReuse.ExpiresAt == first.ExpiresAt, "Explicit reuse replaced code");
        foreach (var json in new[] { "{", "[]", "true", "{\"regenerate\":\"yes\"}", "{\"regenerate\":null}" })
            await Expect(HttpStatusCode.BadRequest, await http.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json")), "Malformed issuance body");
        Check((await db.ClassJoinCodes.AsNoTracking().SingleAsync(c => c.ClassRoomsid == room.Id)).Code == first.Code, "Invalid request replaced code");

        var renewed = await Issue(path, true);
        Check(renewed.Code != first.Code && renewed.ExpiresAt == clock.GetUtcNow().AddMinutes(10), "Explicit renewal did not replace code/lifetime");
        Check(await db.ClassJoinCodes.CountAsync(c => c.ClassRoomsid == room.Id) == 1, "Multiple active codes for class");
        Check(!await db.ClassJoinCodes.AnyAsync(c => c.Code == first.Code), "Old code retained after replacement");
        clock.Set(renewed.ExpiresAt.AddTicks(-10));
        Check((await Issue(path)).Code == renewed.Code, "Code expired before boundary");
        clock.Set(renewed.ExpiresAt);
        var expiredReplacement = await Issue(path);
        Check(expiredReplacement.Code != renewed.Code && expiredReplacement.ExpiresAt == renewed.ExpiresAt.AddMinutes(10), "Exact expiry boundary must issue replacement");
        var other = await Issue($"/classes/{otherRoom.Id}/join-code");
        Check(other.Code != expiredReplacement.Code, "Two classes share current code");

        clock.Set(expiredReplacement.ExpiresAt);
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => http.PostAsync(path, null)));
        var concurrentCodes = new List<ClassJoinCodeDto>();
        foreach (var response in concurrent)
        {
            using (response)
            {
                Check(response.StatusCode == HttpStatusCode.OK, "Concurrent issuance failed");
                concurrentCodes.Add((await response.Content.ReadFromJsonAsync<ClassJoinCodeDto>())!);
            }
        }
        Check(concurrentCodes.Select(c => c.Code).Distinct().Count() == 1, "Concurrent opens issued competing codes");
        Check(concurrentCodes.All(c => c.ExpiresAt == clock.GetUtcNow().AddMinutes(10)), "Concurrent reuse changed expiry");
        var replacements = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => http.PostAsJsonAsync(path, new { regenerate = true })));
        var replacedCodes = new List<string>();
        foreach (var response in replacements)
        {
            using (response)
            {
                Check(response.StatusCode == HttpStatusCode.OK, "Concurrent renewal failed");
                replacedCodes.Add((await response.Content.ReadFromJsonAsync<ClassJoinCodeDto>())!.Code);
            }
        }
        var final = await Issue(path);
        Check(replacedCodes.Distinct().Count() == 4 && replacedCodes.Contains(final.Code), "Concurrent renewals not serialized");

        await db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE join_code_collision_attempts;
            CREATE FUNCTION collide_test_join_code() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('join_code_collision_attempts') = 1 THEN
                    RAISE EXCEPTION 'Test code collision' USING ERRCODE = '23505', CONSTRAINT = 'class_join_codes_code_key';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER collide_test_join_code BEFORE INSERT OR UPDATE ON class_join_codes
                FOR EACH ROW EXECUTE FUNCTION collide_test_join_code();
            """);
        var retried = await Issue(path, true);
        Check(retried.Code != final.Code, "Collision retry failed to replace code");
        await db.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER collide_test_join_code ON class_join_codes;
            DROP FUNCTION collide_test_join_code();
            DROP SEQUENCE join_code_collision_attempts;
            CREATE FUNCTION reject_test_join_code() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Test code collision' USING ERRCODE = '23505', CONSTRAINT = 'class_join_codes_code_key';
            END $$;
            CREATE TRIGGER reject_test_join_code BEFORE INSERT OR UPDATE ON class_join_codes
                FOR EACH ROW EXECUTE FUNCTION reject_test_join_code();
            """);
        await Expect(HttpStatusCode.ServiceUnavailable, await http.PostAsJsonAsync(path, new { regenerate = true }), "Exhausted collisions");
        Check((await db.ClassJoinCodes.AsNoTracking().SingleAsync(c => c.ClassRoomsid == room.Id)).Code == retried.Code, "Failed regeneration invalidated old code");
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_test_join_code ON class_join_codes; DROP FUNCTION reject_test_join_code();");

        var allCodes = await db.ClassJoinCodes.AsNoTracking().ToArrayAsync();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE public.class_join_codes");
        var migration = await File.ReadAllTextAsync("TemanBicaraAPI.MobileAPI/Database/004-class-join-codes.sql");
        await RunMigration();
        db.ClassJoinCodes.AddRange(allCodes);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var beforeMigration = JsonSerializer.Serialize(await db.ClassJoinCodes.AsNoTracking().OrderBy(c => c.ClassRoomsid).ToArrayAsync());
        await RunMigration();
        Check(JsonSerializer.Serialize(await db.ClassJoinCodes.AsNoTracking().OrderBy(c => c.ClassRoomsid).ToArrayAsync()) == beforeMigration, "Rerunning migration lost current codes");
        Check(await db.Database.SqlQueryRaw<bool>("SELECT relrowsecurity AS \"Value\" FROM pg_class WHERE oid = 'public.class_join_codes'::regclass").SingleAsync(), "Join code table lacks RLS");
        await Expect(HttpStatusCode.NoContent, await http.DeleteAsync($"/classes/{room.Id}"), "Delete class with active code");
        Check(!await db.ClassJoinCodes.AnyAsync(c => c.ClassRoomsid == room.Id), "Class deletion left usable code");
        Check(await db.ClassJoinCodes.AnyAsync(c => c.ClassRoomsid == otherRoom.Id), "Class deletion removed another class code");
        Console.WriteLine($"PASS: POST /classes/{{classId}}/join-code ({checks} HTTP/PostgreSQL/clock/migration assertions).");
        return checks;

        async Task RunMigration()
        {
            await using var connection = new Npgsql.NpgsqlConnection(db.Database.GetConnectionString());
            await connection.OpenAsync();
            await using var command = new Npgsql.NpgsqlCommand(migration, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
