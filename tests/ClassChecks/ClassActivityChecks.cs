using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Entities;

static class ClassActivityChecks
{
    public static async Task<int> Run(HttpClient http, TemanBicaraDbContext db, User teacher, User otherTeacher,
        User callerStudent, User otherStudent, Action<User?> asUser, ClassTestClock clock, Func<Task<string>> snapshot)
    {
        var checks = 0;
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
        async Task Expect(HttpStatusCode status, HttpResponseMessage response, string message)
        {
            using (response) Check(response.StatusCode == status, message + ": " + await response.Content.ReadAsStringAsync());
        }
        string Payload(params (string Id, string Label)[] items) => JsonSerializer.Serialize(new
        { version = 1, items = items.Select(item => new { assetId = item.Id, label = item.Label }) });
        var pure = new MessageWordCounts();
        foreach (var invalid in new string?[] { null, "{", "null", "[]", "{}", "{\"version\":2,\"items\":[]}",
            "{\"version\":1,\"items\":[]}", "{\"version\":1,\"items\":[{\"assetId\":\"a\",\"label\":\" \"}]}",
            "{\"version\":1,\"items\":[{\"assetId\":12,\"label\":\"Mau\"}]}",
            "{\"version\":1,\"version\":2,\"items\":[{\"assetId\":\"a\",\"label\":\"Mau\"}]}",
            "{\"version\":1,\"items\":[{\"assetId\":\"a\",\"label\":\"Mau\",\"label\":\"Air\"}]}",
            "{\"version\":1,\"items\":[{\"assetId\":\"a\",\"label\":\"Mau\"},{}]}" }) pure.Add(invalid);
        Check(pure.IgnoredMessageCount == 12 && pure.MessageCount == 0 && pure.TotalWords == 0 && pure.Words().Count == 0,
            "Invalid payloads must be excluded atomically, with an explicit quality count");
        pure.Add(Payload(("a", "Mau"), ("a", "Mau"), ("b", "Saya Mau"), ("c", "mau")));
        Check(pure.TotalWords == 4 && pure.MessageCount == 1, "Card occurrences or multiword labels split incorrectly");
        Check(pure.Words().Select(w => w.Word).SequenceEqual(new[] { "Mau", "Saya Mau", "mau" }), "Ranking tie order or label casing changed");

        var cutoff = DateTime.SpecifyKind(clock.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
        var joinedAt = cutoff.AddHours(-2);
        var student = new User { Id = Guid.NewGuid(), UserName = "ReportStudent", Email = "report-student@example.test",
            Password = "test-hash", Rolesid = 2, EmailVerifiedAt = DateTime.UtcNow };
        var zero = new User { Id = Guid.NewGuid(), UserName = "ReportZero", Email = "report-zero@example.test",
            Password = "test-hash", Rolesid = 2, EmailVerifiedAt = DateTime.UtcNow };
        db.Users.AddRange(student, zero);
        var room = new ClassRoom { ClassName = "Activity Report Checks" };
        room.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
        foreach (var user in new[] { student, otherStudent, zero })
            room.ClassRoomsStudents.Add(new() { Studentid = user.Id, JoinedAt = joinedAt });
        var empty = new ClassRoom { ClassName = "Empty Activity Report Checks" };
        empty.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
        db.ClassRooms.AddRange(room, empty);
        var a = new Session { Usersid = student.Id, StartedAt = cutoff.AddDays(-1) };
        var b = new Session { Usersid = otherStudent.Id, EndedAt = null };
        var foreign = new Session { Usersid = otherTeacher.Id };
        void Event(Session session, DateTime when, string? payload, string type = "message_completed") =>
            session.EventLogs.Add(new() { EventType = type, CreatedAt = when, Payload = payload, ReceivedAt = cutoff });
        Event(a, joinedAt.AddMinutes(-1), Payload(("old", "Before Joining")));
        Event(a, joinedAt, Payload(("old-a", "Mau"), ("old-a", "Mau"), ("deleted-image", "Nama Lama")));
        Event(a, cutoff, Payload(("different-image", "Mau"), ("multi", "Saya Mau"), ("c", "Air")));
        Event(a, cutoff.AddMinutes(-1), Payload(("x", "Not Completed")), "asset_selected");
        Event(a, cutoff.AddSeconds(1), Payload(("x", "Future")));
        Event(a, cutoff.AddMinutes(-1), "{\"version\":2,\"items\":[]}");
        Event(a, cutoff.AddMinutes(-1), "{\"version\":1,\"items\":[{\"assetId\":\"x\",\"label\":\"Partial\"},{}]}");
        Event(b, cutoff.AddMinutes(-1), Payload(("b", "Main"), ("b", "Main"), ("a", "Mau")));
        Event(foreign, cutoff.AddMinutes(-1), Payload(("x", "Teacher Private")));
        db.Sessions.AddRange(a, b, foreign);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var path = $"/classes/{room.Id}/activity-summary";
        var before = await snapshot();
        asUser(null);
        await Expect(HttpStatusCode.Unauthorized, await http.GetAsync(path), "Anonymous report");
        asUser(callerStudent);
        await Expect(HttpStatusCode.Forbidden, await http.GetAsync(path), "Student report");
        asUser(otherTeacher);
        await Expect(HttpStatusCode.NotFound, await http.GetAsync(path + "?userId=" + teacher.Id), "Teacher identity spoof");
        asUser(teacher);
        await Expect(HttpStatusCode.BadRequest, await http.GetAsync("/classes/0/activity-summary"), "Nonpositive report class ID");
        await Expect(HttpStatusCode.NotFound, await http.GetAsync("/classes/9223372036854775807/activity-summary"), "Missing report class");
        using (var response = await http.GetAsync(path))
        {
            Check(response.StatusCode == HttpStatusCode.OK, "Report response: " + await response.Content.ReadAsStringAsync());
            Check(response.Headers.CacheControl?.NoStore == true, "Student activity response may be cached");
            var report = (await response.Content.ReadFromJsonAsync<ClassActivitySummaryDto>())!;
            Check(report.ClassId == room.Id && report.ClassName == room.ClassName && report.Metric == MessageWordCounts.Metric
                && report.Scope == "current_membership" && report.AsOf == clock.GetUtcNow(), "Report metadata");
            Check(report.Students.Count == 3 && report.Students.All(s => s.JoinedAt.Offset == TimeSpan.Zero), "Roster or UTC membership dates");
            var first = report.Students.Single(s => s.Id == student.Id);
            Check(first.MessageCount == 2 && first.TotalWords == 6 && first.IgnoredMessageCount == 2,
                "Eligible messages/card counts/quality: " + JsonSerializer.Serialize(first));
            Check(first.Words.Select(w => (w.Word, w.Frequency)).SequenceEqual(new[] { ("Mau", 3L), ("Air", 1L), ("Nama Lama", 1L), ("Saya Mau", 1L) }),
                "Word ranking, repeated occurrence, same-label merging, or historical label preservation");
            var second = report.Students.Single(s => s.Id == otherStudent.Id);
            Check(second.MessageCount == 1 && second.TotalWords == 3 && second.Words[0] == new WordFrequencyDto("Main", 2), "Student attribution");
            var inactive = report.Students.Single(s => s.Id == zero.Id);
            Check(inactive.MessageCount == 0 && inactive.TotalWords == 0 && inactive.Words.Count == 0 && inactive.IgnoredMessageCount == 0, "No-data student fabricated usage");
            var json = await response.Content.ReadAsStringAsync();
            Check(!json.Contains("Teacher Private") && !json.Contains("Before Joining") && !json.Contains("Future")
                && !json.Contains("Not Completed") && !json.Contains("Partial") && !json.Contains("password", StringComparison.OrdinalIgnoreCase)
                && !json.Contains("email", StringComparison.OrdinalIgnoreCase) && !json.Contains("payload", StringComparison.OrdinalIgnoreCase), "Report leaked excluded activity/private account/payload data");
        }
        var emptyReport = (await http.GetFromJsonAsync<ClassActivitySummaryDto>($"/classes/{empty.Id}/activity-summary"))!;
        Check(emptyReport.Students.Count == 0, "Empty class report");
        Check(await snapshot() == before, "Report mutated stored records");

        clock.Advance(TimeSpan.FromHours(1));
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.ClassRoomsStudents.Where(m => m.ClassRoomsid == room.Id && m.Studentid == student.Id).ExecuteDeleteAsync();
            var waiting = http.GetAsync(path);
            await WaitForLock(waiting, "class_rooms_students");
            await transaction.CommitAsync();
            using var response = await waiting;
            Check(response.StatusCode == HttpStatusCode.OK, "Report after concurrent leave");
            var report = (await response.Content.ReadFromJsonAsync<ClassActivitySummaryDto>())!;
            Check(report.Students.All(s => s.Id != student.Id), "Removed student's history leaked after concurrent leave");
        }
        var rejoinCutoff = DateTime.SpecifyKind(clock.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
        db.ClassRoomsStudents.Add(new() { ClassRoomsid = room.Id, Studentid = student.Id, JoinedAt = rejoinCutoff.AddSeconds(-30) });
        var rejoinedSession = new Session { Usersid = student.Id };
        Event(rejoinedSession, rejoinCutoff.AddSeconds(-10), Payload(("x", "After Rejoin")));
        db.Sessions.Add(rejoinedSession);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var afterRejoin = (await http.GetFromJsonAsync<ClassActivitySummaryDto>(path))!.Students.Single(s => s.Id == student.Id);
        Check(afterRejoin.TotalWords == 1 && afterRejoin.MessageCount == 1 && afterRejoin.IgnoredMessageCount == 0
            && afterRejoin.Words.Single().Word == "After Rejoin", "Rejoining exposed previous membership activity");

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.ClassRoomsTeachers.Where(m => m.ClassRoomsid == room.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Teachersid, otherTeacher.Id));
            var waiting = http.GetAsync(path);
            await WaitForLock(waiting, "class_rooms_teachers");
            await transaction.CommitAsync();
            await Expect(HttpStatusCode.NotFound, await waiting, "Stale owner report");
        }
        asUser(otherTeacher);
        await Expect(HttpStatusCode.OK, await http.GetAsync(path), "Current owner report");
        var beforeCancellation = await snapshot();
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM public.class_rooms WHERE id = {room.Id} FOR UPDATE");
            using var cancel = new CancellationTokenSource();
            var waiting = http.GetAsync(path, cancel.Token);
            await WaitForLock(waiting, "class_rooms");
            cancel.Cancel();
            try { using var response = await waiting; throw new Exception("Canceled report returned a result"); }
            catch (OperationCanceledException) { Check(true, "Cancellation aborts waiting report"); }
            await transaction.RollbackAsync();
        }
        Check(await snapshot() == beforeCancellation, "Canceled report changed stored records");
        Console.WriteLine($"PASS: GET /classes/{{classId}}/activity-summary ({checks} HTTP/PostgreSQL/parser/privacy assertions).");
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
                if ((bool)(await command.ExecuteScalarAsync())!) { Check(true, "Report waits for access change"); return; }
                await Task.Delay(25);
            }
            throw new Exception("Report did not wait for " + table);
        }
    }
}
