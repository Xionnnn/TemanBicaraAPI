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
        User otherTeacher, User student, Action<User?> asUser, ClassTestClock clock, ClassJoinCodeStore codes)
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
        Check(!codes.GetSnapshot().Any(), "Unauthorized issuance wrote a code");

        var first = await Issue(path);
        Check(first.ClassId == room.Id && ClassJoinCodes.IsValid(first.Code), "Code format/class");
        Check(first.ServerTime == clock.GetUtcNow() && first.ExpiresAt - first.ServerTime == TimeSpan.FromMinutes(10), "Initial ten-minute lifetime/server clock");
        Check(first.ExpiresAt.Offset == TimeSpan.Zero, "Expiry must use UTC");
        var stored = codes.GetSnapshot().Single(c => c.ClassId == room.Id);
        Check(stored.Code == first.Code && stored.ExpiresAt == first.ExpiresAt && stored.IssuedAt == first.ServerTime, "Process-local code state");
        clock.Advance(TimeSpan.FromMinutes(2));
        var reused = await Issue(path);
        Check(reused.Code == first.Code && reused.ExpiresAt == first.ExpiresAt && reused.ServerTime == clock.GetUtcNow(), "Opening modal extends or replaces active code");
        var explicitReuse = await Issue(path, false);
        Check(explicitReuse.Code == first.Code && explicitReuse.ExpiresAt == first.ExpiresAt, "Explicit reuse replaced code");
        foreach (var json in new[] { "{", "[]", "true", "{\"regenerate\":\"yes\"}", "{\"regenerate\":null}" })
            await Expect(HttpStatusCode.BadRequest, await http.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json")), "Malformed issuance body");
        Check((codes.GetSnapshot().Single(c => c.ClassId == room.Id)).Code == first.Code, "Invalid request replaced code");

        var renewed = await Issue(path, true);
        Check(renewed.Code != first.Code && renewed.ExpiresAt == clock.GetUtcNow().AddMinutes(10), "Explicit renewal did not replace code/lifetime");
        Check(codes.GetSnapshot().Count(c => c.ClassId == room.Id) == 1, "Multiple active codes for class");
        Check(codes.Find(first.Code) is null, "Old code retained after replacement");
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

        var retainedOther = await Issue($"/classes/{otherRoom.Id}/join-code");
        await Expect(HttpStatusCode.NoContent, await http.DeleteAsync($"/classes/{room.Id}"), "Delete class with active code");
        Check(!codes.GetSnapshot().Any(c => c.ClassId == room.Id), "Class deletion left usable code");
        Check(codes.GetSnapshot().Any(c => c.ClassId == otherRoom.Id && c.Code == retainedOther.Code), "Class deletion removed another class code");
        Check(await db.Database.SqlQueryRaw<bool>("SELECT to_regclass('public.class_join_codes') IS NULL AS \"Value\"").SingleAsync(),
            "Code endpoints must work without a class_join_codes table");
        Console.WriteLine($"PASS: POST /classes/{{classId}}/join-code ({checks} HTTP/PostgreSQL/runtime-state assertions).");
        return checks;
    }
}
