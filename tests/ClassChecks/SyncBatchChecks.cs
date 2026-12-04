using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Entities;

static class SyncBatchChecks
{
    public static async Task<int> Run(HttpClient http, TemanBicaraDbContext db, User teacher, User otherStudent,
        User unsupported, Action<User?> asUser, ClassTestClock clock)
    {
        var checks = 0;
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
        var stamp = DateTime.SpecifyKind(clock.GetUtcNow().UtcDateTime.AddMinutes(-1), DateTimeKind.Unspecified);
        string Time(DateTime? value = null) => DateTime.SpecifyKind(value ?? stamp, DateTimeKind.Utc).ToString("O");
        JsonObject Data(object value) => (JsonObject)JsonSerializer.SerializeToNode(value)!;
        JsonObject Op(string entity, Guid id, JsonObject data, string action = "upsert") => new()
        { ["operationId"] = Guid.NewGuid().ToString("N"), ["entity"] = entity, ["action"] = action,
            ["recordId"] = id.ToString(), ["data"] = data };
        JsonObject Session(Guid id) => Op("session", id, Data(new { startedAt = Time(), endedAt = (string?)null, createdAt = Time(), updatedAt = Time() }));
        JsonObject Asset(Guid id, string name = "Air", string action = "upsert") => Op("asset", id,
            Data(new { assetName = name, defaultName = "", sourceType = "custom", createdAt = Time(), updatedAt = Time() }), action);
        JsonObject Event(Guid id, Guid parent, Guid word, bool completed = true) => Op("event", id,
            Data(new { sessionId = parent, eventType = completed ? "message_completed" : "asset_selected",
                payload = completed ? Data(new { version = 1, items = new[] { new { assetId = word, label = "Air" }, new { assetId = word, label = "Air" } } })
                    : Data(new { version = 1, assetId = word, label = "Pilih" }), createdAt = Time(), updatedAt = Time() }));
        JsonObject Batch(params JsonObject[] records) => new() { ["version"] = 1, ["batchId"] = Guid.NewGuid().ToString(),
            ["operations"] = new JsonArray(records.Select(record => record.DeepClone()).ToArray()) };
        async Task Expect(HttpStatusCode status, JsonNode? body, string message, string? code = null)
        {
            using var response = await http.PostAsync("/sync/batches", new StringContent(
                body?.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "null", Encoding.UTF8, "application/json"));
            var text = await response.Content.ReadAsStringAsync();
            Check(response.StatusCode == status, message + ": " + (int)response.StatusCode + " " + text);
            if (status == HttpStatusCode.NoContent) Check(text.Length == 0, "Success must have an empty body");
            if (code is not null) Check(JsonNode.Parse(text)?["code"]?.GetValue<string>() == code, message + " error code");
        }
        var student = new User { Id = Guid.NewGuid(), UserName = "sync_student", Email = "sync-student@example.test",
            Password = "test-hash", Rolesid = 2, EmailVerifiedAt = DateTime.UtcNow };
        var room = new ClassRoom { ClassName = "Sync Report Checks" };
        room.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
        room.ClassRoomsStudents.Add(new() { Studentid = student.Id, JoinedAt = stamp.AddMinutes(-1) });
        var builtin = new Asset { Id = Guid.NewGuid(), AssetName = "Builtin", DefaultName = "Builtin", SourceType = "builtin", CreatedAt = stamp, UpdatedAt = stamp };
        var foreign = new Asset { Id = Guid.NewGuid(), Usersid = otherStudent.Id, AssetName = "Private", DefaultName = "", SourceType = "custom", CreatedAt = stamp, UpdatedAt = stamp };
        db.Users.Add(student); db.ClassRooms.Add(room); db.Assets.AddRange(builtin, foreign); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        asUser(null); await Expect(HttpStatusCode.Unauthorized, Batch(), "Anonymous batch");
        asUser(unsupported); await Expect(HttpStatusCode.Forbidden, Batch(), "Unsupported role");
        asUser(student); await Expect(HttpStatusCode.NoContent, Batch(), "Empty batch");
        await Expect(HttpStatusCode.BadRequest, null, "Null batch", "invalid_input");
        foreach (var invalid in new JsonNode[] { new JsonObject(), new JsonArray(), Batch() })
        {
            if (invalid is JsonObject obj && obj.ContainsKey("version")) obj["version"] = "1";
            await Expect(HttpStatusCode.BadRequest, invalid, "Invalid envelope", "invalid_input");
        }
        var session = Guid.NewGuid(); var asset = Guid.NewGuid(); var selected = Guid.NewGuid(); var completed = Guid.NewGuid();
        var original = Batch(Session(session), Asset(asset), Event(selected, session, builtin.Id, false), Event(completed, session, asset));
        await Expect(HttpStatusCode.NoContent, original, "Student batch ingestion");
        Check(await db.Sessions.AsNoTracking().AnyAsync(s => s.Id == session && s.Usersid == student.Id), "Bearer owns session");
        Check(await db.Assets.AsNoTracking().AnyAsync(a => a.Id == asset && a.Usersid == student.Id && a.AssetName == "Air"), "Bearer owns asset");
        var savedEvent = await db.EventLogs.AsNoTracking().SingleAsync(e => e.Id == completed);
        Check(savedEvent.CreatedAt == stamp && savedEvent.ReceivedAt == DateTime.SpecifyKind(clock.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified), "Occurrence versus server receipt timestamps");
        Check(JsonNode.Parse(savedEvent.Payload!)!["items"]!.AsArray().Count == 2, "Word repetitions preserved");
        var firstReceipt = savedEvent.ReceivedAt;
        clock.Advance(TimeSpan.FromSeconds(1));
        await Expect(HttpStatusCode.NoContent, original, "Lost-response replay");
        await Expect(HttpStatusCode.NoContent, Batch(Session(session), Asset(asset), Event(completed, session, asset)), "Record UUID deduplication with new operation IDs");
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => http.PostAsJsonAsync("/sync/batches", original)));
        foreach (var response in concurrent) { using (response) Check(response.StatusCode == HttpStatusCode.NoContent, "Concurrent replay"); }
        Check(await db.EventLogs.CountAsync(e => e.Id == completed || e.Id == selected) == 2, "No duplicate activity rows");
        Check((await db.EventLogs.AsNoTracking().SingleAsync(e => e.Id == completed)).ReceivedAt == firstReceipt, "First receipt is stable");
        var close = Session(session); close["data"]!["endedAt"] = Time(stamp.AddSeconds(10)); close["data"]!["updatedAt"] = Time(stamp.AddSeconds(10));
        await Expect(HttpStatusCode.NoContent, Batch(close), "Session closure");
        await Expect(HttpStatusCode.NoContent, Batch(Session(session)), "Old open-session replay");
        Check((await db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session)).EndedAt == stamp.AddSeconds(10), "Replay must not reopen a closed session");

        var changed = Event(completed, session, asset); changed["data"]!["payload"]!["items"]![0]!["label"] = "Changed";
        await Expect(HttpStatusCode.Conflict, Batch(changed), "Immutable event snapshot", "sync_conflict");
        var changedSession = Session(session); changedSession["data"]!["startedAt"] = Time(stamp.AddDays(-1));
        await Expect(HttpStatusCode.Conflict, Batch(changedSession), "Immutable session origin", "sync_conflict");
        var missingSession = Guid.NewGuid(); var blockedEvent = Guid.NewGuid();
        await Expect(HttpStatusCode.Conflict, Batch(Event(blockedEvent, missingSession, asset)), "Missing parent", "sync_dependency_missing");
        await Expect(HttpStatusCode.Conflict, Batch(Event(blockedEvent, missingSession, asset), Session(missingSession)), "Parent must precede event", "sync_dependency_missing");
        Check(!await db.Sessions.AnyAsync(s => s.Id == missingSession), "Dependency failure is atomic");
        asUser(otherStudent);
        await Expect(HttpStatusCode.Forbidden, Batch(Session(session)), "Foreign session ownership", "forbidden");
        await Expect(HttpStatusCode.Forbidden, Batch(Asset(asset)), "Foreign asset ownership", "forbidden");
        var otherSession = Guid.NewGuid(); await Expect(HttpStatusCode.NoContent, Batch(Session(otherSession)), "Other student's session");
        await Expect(HttpStatusCode.Forbidden, Batch(Event(completed, otherSession, builtin.Id)), "Foreign event identity", "forbidden");
        asUser(student);
        await Expect(HttpStatusCode.Forbidden, Batch(Event(Guid.NewGuid(), session, foreign.Id)), "Foreign custom asset reference", "forbidden");
        foreach (var action in new[] { "upsert", "delete" })
        {
            await Expect(HttpStatusCode.Forbidden, Batch(Asset(builtin.Id, "Altered", action)), "Protect builtin " + action, "forbidden");
            await Expect(HttpStatusCode.Forbidden, Batch(Asset(foreign.Id, "Altered", action)), "Protect foreign " + action, "forbidden");
        }
        var rollbackAsset = Guid.NewGuid();
        await Expect(HttpStatusCode.Forbidden, Batch(Asset(rollbackAsset), Asset(foreign.Id, action: "delete")), "Whole batch rollback", "forbidden");
        Check(!await db.Assets.AnyAsync(a => a.Id == rollbackAsset), "No partial commit");
        Check((await db.Assets.AsNoTracking().SingleAsync(a => a.Id == builtin.Id)).AssetName == "Builtin", "Builtin unchanged");
        asUser(teacher);
        await Expect(HttpStatusCode.Forbidden, Batch(Session(Guid.NewGuid())), "Teacher preview cannot upload activity", "forbidden");
        await Expect(HttpStatusCode.NoContent, Batch(), "Teacher empty batch");
        var teacherAsset = Guid.NewGuid();
        await Expect(HttpStatusCode.NoContent, Batch(Asset(teacherAsset)), "Teacher owns custom metadata");
        await Expect(HttpStatusCode.NoContent, Batch(Asset(teacherAsset, action: "delete")), "Teacher custom deletion");
        asUser(student);
        var rename = Asset(asset, "Nama terbaru"); rename["data"]!["updatedAt"] = Time(stamp.AddHours(-1));
        await Expect(HttpStatusCode.NoContent, Batch(rename), "Hot edits survive clock rewind");
        Check((await db.Assets.AsNoTracking().SingleAsync(a => a.Id == asset)).AssetName == "Nama terbaru", "Hot name authoritative");
        await Expect(HttpStatusCode.NoContent, Batch(Asset(asset, action: "delete")), "Custom deletion");
        await Expect(HttpStatusCode.NoContent, Batch(Asset(asset, action: "delete")), "Repeated custom deletion");
        Check(!await db.Assets.AnyAsync(a => a.Id == asset) && await db.EventLogs.AnyAsync(e => e.Id == completed), "Deletion preserves history");
        await Expect(HttpStatusCode.NoContent, Batch(Event(completed, session, asset)), "Historical event can reference deleted asset");
        await Expect(HttpStatusCode.NoContent, Batch(), "Empty account batch does not sweep server data");
        Check(await db.Assets.AnyAsync(a => a.Id == builtin.Id) && await db.Assets.AnyAsync(a => a.Id == foreign.Id), "Empty batch preserves unrelated assets");
        asUser(teacher);
        var report = (await http.GetFromJsonAsync<ClassActivitySummaryDto>($"/classes/{room.Id}/activity-summary"))!;
        Check(report.Students.Single().MessageCount == 1 && report.Students.Single().TotalWords == 2, "Uploaded activity reaches teacher report once");
        asUser(student);

        var invalidRecords = new List<JsonObject>();
        void Invalid(Action<JsonObject> mutate, JsonObject? source = null) { var op = (JsonObject)(source ?? Asset(Guid.NewGuid())).DeepClone(); mutate(op); invalidRecords.Add(op); }
        Invalid(op => op["extra"] = "ignored?");
        Invalid(op => op["recordId"] = "123");
        Invalid(op => op["recordId"] = Guid.Empty.ToString());
        Invalid(op => op["operationId"] = "123");
        Invalid(op => op["data"]!["sourceType"] = "builtin");
        Invalid(op => op["data"]!["usersid"] = otherStudent.Id.ToString());
        Invalid(op => op["data"]!["path"] = "file:///private.jpg");
        Invalid(op => op["data"]!["assetName"] = " ");
        Invalid(op => op["data"]!["assetName"] = "bad\0name");
        Invalid(op => op["data"]!["updatedAt"] = "2026-12-04T00:00:00+07:00");
        Invalid(op => op["data"]!["updatedAt"] = true);
        Invalid(op => op["data"]!["createdAt"] = null);
        Invalid(op => op["action"] = "delete", Session(Guid.NewGuid()));
        Invalid(op => op["data"]!["payload"]!["version"] = "1", Event(Guid.NewGuid(), session, builtin.Id));
        Invalid(op => op["data"]!["payload"]!["items"] = new JsonArray(), Event(Guid.NewGuid(), session, builtin.Id));
        Invalid(op => op["data"]!["payload"]!["items"]![0]!["assetId"] = "bad", Event(Guid.NewGuid(), session, builtin.Id));
        Invalid(op => op["data"]!["payload"]!["items"]![0]!["image"] = new JsonObject(), Event(Guid.NewGuid(), session, builtin.Id));
        Invalid(op => op["data"]!["eventType"] = "unknown", Event(Guid.NewGuid(), session, builtin.Id));
        foreach (var op in invalidRecords) await Expect(HttpStatusCode.BadRequest, Batch(op), "Invalid operation", "invalid_input");
        var duplicate = Asset(Guid.NewGuid());
        await Expect(HttpStatusCode.BadRequest, Batch(duplicate, duplicate), "Repeated operation ID", "invalid_input");
        using (var response = await http.PostAsync("/sync/batches", new StringContent("{", Encoding.UTF8, "application/json")))
            Check(response.StatusCode == HttpStatusCode.BadRequest, "Malformed JSON");
        var rawDuplicate = Batch().ToJsonString().Replace("\"version\":1", "\"version\":1,\"version\":1");
        using (var response = await http.PostAsync("/sync/batches", new StringContent(rawDuplicate, Encoding.UTF8, "application/json")))
            Check(response.StatusCode == HttpStatusCode.BadRequest, "Duplicate envelope fields");
        await Expect(HttpStatusCode.NoContent, Batch(Enumerable.Range(0, 100).Select(_ => Asset(Guid.NewGuid())).ToArray()), "100 operation boundary");
        await Expect(HttpStatusCode.BadRequest, Batch(Enumerable.Range(0, 101).Select(_ => Asset(Guid.NewGuid())).ToArray()), "101 operation rejection", "invalid_input");
        var unicode = Guid.NewGuid();
        await Expect(HttpStatusCode.NoContent, Batch(Asset(unicode, string.Concat(Enumerable.Repeat("界", 100000)))), "UTF-8 batch below 512 KiB");
        await Expect(HttpStatusCode.RequestEntityTooLarge, Batch(Asset(Guid.NewGuid(), new string('x', 530000))), "HTTP body limit");
        Check((await db.Assets.AsNoTracking().SingleAsync(a => a.Id == unicode)).AssetName.Length == 100000, "Unicode stored without loss");
        await ConcurrentOwnership();
        await OrderedAssets();
        await StorageFailure();
        await Cancellation();
        await FrontendBridge();
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            await db.Database.OpenConnectionAsync();
            command.CommandText = "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE'";
            Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 9, "No synchronization table added");
        }
        Console.WriteLine($"PASS: POST /sync/batches ({checks} HTTP/PostgreSQL/privacy/replay assertions).");
        return checks;

        async Task ConcurrentOwnership()
        {
            var collision = Guid.NewGuid();
            asUser(student);
            using var first = new HttpRequestMessage(HttpMethod.Post, "/sync/batches") { Content = JsonContent.Create(Batch(Asset(collision))) };
            first.Headers.Authorization = http.DefaultRequestHeaders.Authorization;
            asUser(otherStudent);
            using var second = new HttpRequestMessage(HttpMethod.Post, "/sync/batches") { Content = JsonContent.Create(Batch(Asset(collision))) };
            second.Headers.Authorization = http.DefaultRequestHeaders.Authorization;
            var responses = await Task.WhenAll(http.SendAsync(first), http.SendAsync(second));
            try { Check(responses.Count(r => r.StatusCode == HttpStatusCode.NoContent) == 1
                    && responses.Count(r => r.StatusCode == HttpStatusCode.Forbidden) == 1, "Concurrent cross-account UUID ownership"); }
            finally { foreach (var response in responses) response.Dispose(); }
            asUser(student);
        }
        async Task OrderedAssets()
        {
            var id = Guid.NewGuid();
            await Expect(HttpStatusCode.NoContent, Batch(Asset(id), Asset(id, action: "delete")), "Create then delete in one batch");
            Check(!await db.Assets.AnyAsync(a => a.Id == id), "Final delete wins inside batch");
            await Expect(HttpStatusCode.NoContent, Batch(Asset(id, action: "delete"), Asset(id, "Restored")), "Delete then upsert in one batch");
            Check((await db.Assets.AsNoTracking().SingleAsync(a => a.Id == id)).AssetName == "Restored", "Final upsert wins inside batch");
        }
        async Task StorageFailure()
        {
            var failedSession = Guid.NewGuid(); var failedAsset = Guid.NewGuid(); var failedEvent = Guid.NewGuid();
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE assets ADD CONSTRAINT sync_fixture_failure CHECK (asset_name <> 'reject-sync-write') NOT VALID");
            try
            {
                await Expect(HttpStatusCode.ServiceUnavailable, Batch(Session(failedSession), Asset(failedAsset, "reject-sync-write"),
                    Event(failedEvent, failedSession, failedAsset)), "Database write failure", "service_unavailable");
                Check(!await db.Sessions.AnyAsync(s => s.Id == failedSession) && !await db.Assets.AnyAsync(a => a.Id == failedAsset)
                    && !await db.EventLogs.AnyAsync(e => e.Id == failedEvent), "Database failure rolls back all entity writes");
            }
            finally { await db.Database.ExecuteSqlRawAsync("ALTER TABLE assets DROP CONSTRAINT sync_fixture_failure"); }
        }
        async Task Cancellation()
        {
            var id = Guid.NewGuid();
            await using var blocker = new Npgsql.NpgsqlConnection(db.Database.GetConnectionString());
            await blocker.OpenAsync(); await using var transaction = await blocker.BeginTransactionAsync();
            await using (var command = new Npgsql.NpgsqlCommand("LOCK TABLE assets IN ACCESS EXCLUSIVE MODE", blocker, transaction))
                await command.ExecuteNonQueryAsync();
            using var cancel = new CancellationTokenSource();
            var pending = http.PostAsJsonAsync("/sync/batches", Batch(Asset(id)), cancel.Token);
            await using var observer = new Npgsql.NpgsqlConnection(db.Database.GetConnectionString());
            await observer.OpenAsync(); var waiting = false;
            for (var attempt = 0; attempt < 200 && !pending.IsCompleted; attempt++)
            {
                await using var query = new Npgsql.NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND wait_event_type='Lock' AND query LIKE '%assets%')", observer);
                if ((bool)(await query.ExecuteScalarAsync())!) { waiting = true; break; }
                await Task.Delay(10);
            }
            cancel.Cancel();
            try { using var response = await pending; throw new Exception("Canceled batch returned a response"); }
            catch (OperationCanceledException) { Check(waiting, "Cancellation reached a waiting PostgreSQL batch"); }
            await transaction.RollbackAsync();
            Check(!await db.Assets.AnyAsync(a => a.Id == id), "Canceled batch did not commit");
        }
        async Task FrontendBridge()
        {
            var frontendRoot = Environment.GetEnvironmentVariable("TEMANBICARA_FE_ROOT");
            if (string.IsNullOrEmpty(frontendRoot)) { Console.WriteLine("SKIP: FE recorder/report bridge (set TEMANBICARA_FE_ROOT)."); return; }
            asUser(teacher);
            var teacherCredential = http.DefaultRequestHeaders.Authorization!.Parameter;
            using var created = await http.PostAsJsonAsync("/classes", new { className = "Recorder Pipeline Checks" });
            Check(created.StatusCode == HttpStatusCode.Created, "Teacher creates the recorder fixture class");
            var classroom = (await created.Content.ReadFromJsonAsync<ClassSummaryDto>())!;
            var code = (await (await http.PostAsJsonAsync($"/classes/{classroom.Id}/join-code", new { regenerate = false }))
                .Content.ReadFromJsonAsync<ClassJoinCodeDto>())!;
            asUser(student);
            var studentCredential = http.DefaultRequestHeaders.Authorization!.Parameter;
            using var joined = await http.PostAsJsonAsync("/me/classes/join", new { code = code.Code });
            Check(joined.StatusCode == HttpStatusCode.OK, "Student joins through the actual API");
            Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == classroom.Id && m.Studentid == student.Id), "Membership is persisted");
            asUser(otherStudent); var otherCredential = http.DefaultRequestHeaders.Authorization!.Parameter;
            asUser(student);
            clock.Advance(TimeSpan.FromMinutes(1));
            var script = Path.Combine(frontendRoot, "scripts", "sync-integration.cjs");
            var start = new ProcessStartInfo("node") { WorkingDirectory = frontendRoot, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.ArgumentList.Add(script);
            start.Environment["EXPO_PUBLIC_API_URL"] = http.BaseAddress!.ToString().TrimEnd('/');
            start.Environment["TEMANBICARA_SYNC_TEST_CREDENTIAL"] = studentCredential;
            start.Environment["TEMANBICARA_SYNC_TEST_USER"] = student.Id.ToString();
            start.Environment["TEMANBICARA_SYNC_TEST_TEACHER_CREDENTIAL"] = teacherCredential;
            start.Environment["TEMANBICARA_SYNC_TEST_TEACHER_USER"] = teacher.Id.ToString();
            start.Environment["TEMANBICARA_SYNC_TEST_OTHER_CREDENTIAL"] = otherCredential;
            start.Environment["TEMANBICARA_SYNC_TEST_OTHER_USER"] = otherStudent.Id.ToString();
            start.Environment["TEMANBICARA_SYNC_TEST_CLASS"] = classroom.Id.ToString();
            start.Environment["TEMANBICARA_SYNC_TEST_TIME"] = Time(clock.GetUtcNow().UtcDateTime.AddSeconds(-30));
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60)); }
            catch (TimeoutException) { process.Kill(entireProcessTree: true); throw; }
            Check(process.ExitCode == 0, "FE recorder/SQLite/upload/report/render bridge: " + await errors);
            var result = JsonNode.Parse(await output)!;
            var bridgeSession = Guid.Parse(result["session"]!.GetValue<string>());
            var otherSession = Guid.Parse(result["otherSession"]!.GetValue<string>());
            var removedAsset = Guid.Parse(result["asset"]!.GetValue<string>());
            var lostAsset = Guid.Parse(result["lostAsset"]!.GetValue<string>());
            Check(await db.Sessions.AnyAsync(s => s.Id == bridgeSession && s.Usersid == student.Id && s.EndedAt != null), "Actual recorder session UUID/owner/closure persisted");
            Check(await db.EventLogs.CountAsync(e => e.Sessionsid == bridgeSession) == 7, "Five selections plus two completed messages, without replay duplicates");
            Check(await db.EventLogs.CountAsync(e => e.Sessionsid == otherSession && e.Sessions.Usersid == otherStudent.Id) == 2, "Switched account uploads only its own activity");
            Check(!await db.Assets.AnyAsync(a => a.Id == removedAsset || a.Id == lostAsset), "Hot deletion wins after lost response");
            Check(!(await db.EventLogs.AsNoTracking().Where(e => e.Sessionsid == bridgeSession).Select(e => e.Payload).ToArrayAsync())
                .Any(payload => payload!.Contains("file:") || payload.Contains("custom-images")), "Local paths never reached Cold");
            Check(result["renderCases"]!.GetValue<int>() == 3, "Actual teacher component renders server statistics at phone/tablet/large-text dimensions");
            asUser(teacher);
            var report = (await http.GetFromJsonAsync<ClassActivitySummaryDto>($"/classes/{classroom.Id}/activity-summary"))!;
            var summary = report.Students.Single();
            Check(summary.Id == student.Id && summary.MessageCount == 2 && summary.TotalWords == 5, "Known recorder sentence and word totals reach the report");
            Check(summary.Words.Select(w => (w.Word, w.Frequency)).SequenceEqual(new[] { ("Saya", 2L), ("minum", 2L), ("mau", 1L) }), "Known historical ranking and tie order");
            using (var removed = await http.DeleteAsync($"/classes/{classroom.Id}/students/{student.Id}"))
                Check(removed.StatusCode == HttpStatusCode.NoContent, "Teacher removes the synced student");
            report = (await http.GetFromJsonAsync<ClassActivitySummaryDto>($"/classes/{classroom.Id}/activity-summary"))!;
            Check(report.Students.Count == 0 && await db.EventLogs.CountAsync(e => e.Sessionsid == bridgeSession) == 7, "Removal hides the student without deleting activity");
            clock.Advance(TimeSpan.FromMinutes(1));
            asUser(student);
            using (var rejoined = await http.PostAsJsonAsync("/me/classes/join", new { code = code.Code }))
                Check(rejoined.StatusCode == HttpStatusCode.OK, "Student rejoins with still-valid code");
            asUser(teacher);
            report = (await http.GetFromJsonAsync<ClassActivitySummaryDto>($"/classes/{classroom.Id}/activity-summary"))!;
            Check(report.Students.Single().MessageCount == 0 && report.Students.Single().TotalWords == 0, "Rejoin excludes activity from the former membership");
            var afterJoin = Time(clock.GetUtcNow().UtcDateTime);
            var newSession = Guid.NewGuid(); var newEvent = Guid.NewGuid();
            var sessionOp = Session(newSession);
            sessionOp["data"]!["startedAt"] = afterJoin; sessionOp["data"]!["createdAt"] = afterJoin; sessionOp["data"]!["updatedAt"] = afterJoin;
            var eventOp = Event(newEvent, newSession, removedAsset);
            eventOp["data"]!["createdAt"] = afterJoin; eventOp["data"]!["updatedAt"] = afterJoin;
            eventOp["data"]!["payload"] = new JsonObject { ["version"] = 1,
                ["items"] = new JsonArray(result["cards"]![0]!.DeepClone(), result["cards"]![2]!.DeepClone()) };
            asUser(student); await Expect(HttpStatusCode.NoContent, Batch(sessionOp, eventOp), "Post-rejoin activity upload");
            asUser(teacher);
            report = (await http.GetFromJsonAsync<ClassActivitySummaryDto>($"/classes/{classroom.Id}/activity-summary"))!;
            Check(report.Students.Single().MessageCount == 1 && report.Students.Single().TotalWords == 2, "Only new-membership activity is counted after rejoin");
            asUser(student);
            Console.WriteLine("PASS: real class create/join -> ActivityRecorder -> durable SQLite/outbox -> HTTP -> PostgreSQL -> report -> teacher component (2 sentences, 5 words; Saya=2, mau=1, minum=2), plus offline/replay/account switch/removal/rejoin.");
        }
    }
}
