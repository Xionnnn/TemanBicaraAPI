using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.ResponseModels.Common;
using TemanBicaraAPI.Entities;

static class JoinClassChecks
{
    public static async Task<int> Run(HttpClient http, TemanBicaraDbContext db, User teacher,
        User otherTeacher, User student, User otherStudent, Action<User?> asUser, ClassTestClock clock)
    {
        var checks = 0;
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
        async Task Expect(HttpStatusCode status, HttpResponseMessage response, string message, string? errorCode = null)
        {
            using (response)
            {
                Check(response.StatusCode == status, message + ": " + await response.Content.ReadAsStringAsync());
                if (errorCode is not null) Check((await response.Content.ReadFromJsonAsync<ApiError>())?.Code == errorCode, message + " error code");
            }
        }
        async Task<ClassRoom> Room(string name)
        {
            var value = new ClassRoom { ClassName = name };
            value.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
            db.ClassRooms.Add(value);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return value;
        }
        async Task<ClassJoinCodeDto> Issue(ClassRoom room, bool regenerate = false)
        {
            asUser(teacher);
            using var response = await http.PostAsJsonAsync($"/classes/{room.Id}/join-code", new { regenerate });
            Check(response.StatusCode == HttpStatusCode.OK, "Issuing code for join checks failed");
            return (await response.Content.ReadFromJsonAsync<ClassJoinCodeDto>())!;
        }
        Task<HttpResponseMessage> Join(string? code) => http.PostAsJsonAsync("/me/classes/join", new { code });
        var room = await Room("Student Join Checks");
        var code = await Issue(room);
        asUser(null);
        await Expect(HttpStatusCode.Unauthorized, await Join(code.Code), "Anonymous join");
        asUser(teacher);
        await Expect(HttpStatusCode.Forbidden, await Join(code.Code), "Teacher join");
        asUser(student);
        await Expect(HttpStatusCode.UnsupportedMediaType, await http.PostAsync("/me/classes/join", null), "Missing JSON content type");
        await Expect(HttpStatusCode.BadRequest, await http.PostAsync("/me/classes/join", new StringContent("", Encoding.UTF8, "application/json")), "Empty JSON join body");
        foreach (var json in new[] { "{", "null", "[]", "true", "{}", "{\"code\":12}" })
            await Expect(HttpStatusCode.BadRequest, await http.PostAsync("/me/classes/join", new StringContent(json, Encoding.UTF8, "application/json")), "Malformed join body");
        foreach (var invalid in new string?[] { null, "", " ", "EXAMPLE", "12345678", "ABCD-EFGH", new('A', 65) })
            await Expect(HttpStatusCode.BadRequest, await Join(invalid), "Invalid code format", "invalid_input");
        await Expect(HttpStatusCode.BadRequest, await Join("AAAAAAAA"), "Unknown valid-format code", "invalid_class_code");
        Check(!await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == room.Id), "Invalid join changed membership");

        using (var joined = await http.PostAsJsonAsync("/me/classes/join", new { code = "  " + code.Code.ToLowerInvariant() + "  ", userId = otherStudent.Id }))
        {
            Check(joined.StatusCode == HttpStatusCode.OK, "Valid normalized join failed: " + await joined.Content.ReadAsStringAsync());
            var summary = (await joined.Content.ReadFromJsonAsync<ClassSummaryDto>())!;
            Check(summary.Id == room.Id && summary.ClassName == room.ClassName && summary.StudentCount == 1, "Join summary");
        }
        Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == room.Id && m.Studentid == student.Id), "Authenticated student not joined");
        Check(!await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == room.Id && m.Studentid == otherStudent.Id), "Body userId selected another student");
        var firstJoinedAt = await db.ClassRoomsStudents.Where(m => m.ClassRoomsid == room.Id && m.Studentid == student.Id).Select(m => m.JoinedAt).SingleAsync();
        Check(DateTime.SpecifyKind(firstJoinedAt, DateTimeKind.Utc) == clock.GetUtcNow().UtcDateTime, "Joined-at timestamp");
        clock.Advance(TimeSpan.FromMinutes(1));
        await Expect(HttpStatusCode.OK, await Join(code.Code), "Repeated join");
        Check(await db.ClassRoomsStudents.CountAsync(m => m.ClassRoomsid == room.Id) == 1 &&
            await db.ClassRoomsStudents.Where(m => m.ClassRoomsid == room.Id && m.Studentid == student.Id).Select(m => m.JoinedAt).SingleAsync() == firstJoinedAt,
            "Duplicate join changed original joined_at");
        Check((await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Any(c => c.Id == room.Id), "Joined class absent from student listing");

        asUser(otherStudent);
        var joins = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Join(code.Code)));
        foreach (var response in joins) await Expect(HttpStatusCode.OK, response, "Concurrent duplicate join");
        Check(await db.ClassRoomsStudents.CountAsync(m => m.ClassRoomsid == room.Id) == 2, "Concurrent join duplicated or lost membership");
        asUser(teacher);
        Check((await http.GetFromJsonAsync<ClassStudentDto[]>($"/classes/{room.Id}/students"))!.Length == 2, "Teacher roster stale after joining");
        Check((await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Single(c => c.Id == room.Id).StudentCount == 2, "Teacher count stale after joining");
        var renewed = await Issue(room, true);
        asUser(otherStudent);
        await Expect(HttpStatusCode.BadRequest, await Join(code.Code), "Replaced code", "invalid_class_code");
        await Expect(HttpStatusCode.OK, await Join(renewed.Code), "Replacement code");
        clock.Set(renewed.ExpiresAt);
        await Expect(HttpStatusCode.BadRequest, await Join(renewed.Code), "Expired code at exact boundary", "invalid_class_code");
        var fresh = await Issue(room);
        asUser(otherStudent);
        await Expect(HttpStatusCode.NoContent, await http.DeleteAsync($"/me/classes/{room.Id}"), "Leave before rejoining");
        await Expect(HttpStatusCode.OK, await Join(fresh.Code), "Rejoining after leave");
        Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == room.Id && m.Studentid == otherStudent.Id), "Rejoin not persisted");

        var second = await Room("Second Student Join Checks");
        var secondCode = await Issue(second);
        asUser(student);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_test_student_join() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Test join persistence failure'; END $$;
            CREATE TRIGGER reject_test_student_join BEFORE INSERT ON class_rooms_students
                FOR EACH ROW EXECUTE FUNCTION reject_test_student_join();
            """);
        await Expect(HttpStatusCode.ServiceUnavailable, await Join(secondCode.Code), "Join persistence failure");
        Check(!await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == second.Id), "Failed join persisted a membership");
        Check(await db.ClassJoinCodes.AnyAsync(c => c.ClassRoomsid == second.Id && c.Code == secondCode.Code), "Failed join consumed code");
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_test_student_join ON class_rooms_students; DROP FUNCTION reject_test_student_join();");
        await Expect(HttpStatusCode.OK, await Join(secondCode.Code), "Join after persistence recovery");
        Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == room.Id && m.Studentid == student.Id), "Joining another class removed previous membership");

        var race = await Room("Join Race Checks");
        var raceCode = await Issue(race);
        asUser(student);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM public.class_rooms WHERE id = {race.Id} FOR UPDATE");
            var waiting = Join(raceCode.Code);
            await WaitForLock(waiting, "class_rooms");
            var replacement = ClassJoinCodes.Generate();
            await db.ClassJoinCodes.Where(c => c.ClassRoomsid == race.Id).ExecuteUpdateAsync(set => set.SetProperty(c => c.Code, replacement));
            await transaction.CommitAsync();
            await Expect(HttpStatusCode.BadRequest, await waiting, "Code replaced while join waited", "invalid_class_code");
        }
        Check(!await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == race.Id), "Stale code race joined student");
        raceCode = await Issue(race);
        asUser(student);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM public.class_rooms WHERE id = {race.Id} FOR UPDATE");
            var waiting = Join(raceCode.Code);
            await WaitForLock(waiting, "class_rooms");
            clock.Set(raceCode.ExpiresAt);
            await transaction.CommitAsync();
            await Expect(HttpStatusCode.BadRequest, await waiting, "Code expired while join waited", "invalid_class_code");
        }
        raceCode = await Issue(race);
        asUser(student);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM public.class_rooms WHERE id = {race.Id} FOR UPDATE");
            var waiting = Join(raceCode.Code);
            await WaitForLock(waiting, "class_rooms");
            await db.ClassRoomsTeachers.Where(m => m.ClassRoomsid == race.Id).ExecuteDeleteAsync();
            await db.ClassRooms.Where(c => c.Id == race.Id).ExecuteDeleteAsync();
            await transaction.CommitAsync();
            await Expect(HttpStatusCode.BadRequest, await waiting, "Class deleted while join waited", "invalid_class_code");
        }
        Check(!await db.ClassJoinCodes.AnyAsync(c => c.ClassRoomsid == race.Id) &&
            !await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == race.Id), "Deleted-class join left records");

        var reassigned = await Room("Code Owner Race");
        asUser(teacher);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.ClassRoomsTeachers.Where(m => m.ClassRoomsid == reassigned.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Teachersid, otherTeacher.Id));
            var waiting = http.PostAsync($"/classes/{reassigned.Id}/join-code", null);
            await WaitForLock(waiting, "class_rooms_teachers");
            await transaction.CommitAsync();
            await Expect(HttpStatusCode.NotFound, await waiting, "Old teacher issuance after owner change");
        }
        Check(!await db.ClassJoinCodes.AnyAsync(c => c.ClassRoomsid == reassigned.Id), "Stale owner issued code");

        secondCode = await Issue(second);
        var rateStudent = new User { Id = Guid.NewGuid(), UserName = "rate_student", Email = "rate_student@example.test",
            Password = "test-hash", Rolesid = 2, EmailVerifiedAt = DateTime.UtcNow };
        db.Users.Add(rateStudent);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        asUser(rateStudent);
        for (var attempt = 0; attempt < 60; attempt++)
            await Expect(HttpStatusCode.BadRequest, await Join("AAAAAAAA"), "Within per-account rate limit");
        asUser(rateStudent);
        using (var limited = await Join(secondCode.Code))
        {
            Check(limited.StatusCode == HttpStatusCode.TooManyRequests, "Reissued bearer bypasses account rate limit");
            Check(limited.Headers.RetryAfter?.Delta == TimeSpan.FromSeconds(60), "Rate limit Retry-After");
            Check((await limited.Content.ReadFromJsonAsync<ApiError>())?.Code == "rate_limited", "Rate limit JSON envelope");
        }
        Check(!await db.ClassRoomsStudents.AnyAsync(m => m.Studentid == rateStudent.Id), "Rate-limited join persisted membership");
        Check((await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Length == 0, "Join limiter blocks unrelated class listing");
        asUser(otherStudent);
        await Expect(HttpStatusCode.OK, await Join(secondCode.Code), "Rate limit leaked to another account on same IP");
        Console.WriteLine($"PASS: POST /me/classes/join ({checks} HTTP/PostgreSQL/race/rate-limit assertions).");
        return checks;

        async Task WaitForLock(Task<HttpResponseMessage> pending, string table)
        {
            await using var observer = new NpgsqlConnection(db.Database.GetConnectionString());
            await observer.OpenAsync();
            for (var attempt = 0; attempt < 200 && !pending.IsCompleted; attempt++)
            {
                await using var command = new NpgsqlCommand("""
                    SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname=current_database()
                        AND wait_event_type='Lock' AND query LIKE @table)
                    """, observer);
                command.Parameters.AddWithValue("table", "%" + table + "%");
                if ((bool)(await command.ExecuteScalarAsync())!) { Check(true, "Request waited for competing mutation"); return; }
                await Task.Delay(25);
            }
            throw new Exception("Request did not wait for " + table);
        }
    }
}
