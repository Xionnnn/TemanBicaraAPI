using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TemanBicaraAPI.Commons.Authentication;
using TemanBicaraAPI.Commons.Behaviors;
using TemanBicaraAPI.Contracts.DTOs.Classes;
using TemanBicaraAPI.Contracts.RequestModels.Classes;
using TemanBicaraAPI.Contracts.ResponseModels.Common;
using TemanBicaraAPI.Entities;
using TemanBicaraAPI.MobileAPI.Authentication;
using TemanBicaraAPI.MobileAPI.Controllers.Classes;
using TemanBicaraAPI.MobileAPI.Middleware;

var connection = Environment.GetEnvironmentVariable("TEMANBICARA_CLASS_TEST_DB")
    ?? throw new InvalidOperationException("Set TEMANBICARA_CLASS_TEST_DB to a dedicated loopback PostgreSQL database.");
var settings = new Npgsql.NpgsqlConnectionStringBuilder(connection);
if (settings.Host is not ("127.0.0.1" or "localhost") || settings.Database != "temanbicara_class_tests")
    throw new InvalidOperationException("Only a loopback database named temanbicara_class_tests may be reset.");
var options = new DbContextOptionsBuilder<TemanBicaraDbContext>().UseNpgsql(connection).Options;
await using var db = new ClassTestDatabase(options);
await db.Database.EnsureDeletedAsync();
await db.Database.EnsureCreatedAsync();
db.Roles.AddRange(new Role { Id = 1, RoleName = "Teacher" }, new Role { Id = 2, RoleName = "Student" },
    new Role { Id = 3, RoleName = "Unsupported" });
User MakeUser(string name, long role) => new() { Id = Guid.NewGuid(), UserName = name,
    Email = name + "@example.test", Password = "test-only-password-hash", Rolesid = role,
    EmailVerifiedAt = DateTime.UtcNow };
var teacher = MakeUser("teacher", 1);
var otherTeacher = MakeUser("other_teacher", 1);
var student = MakeUser("student", 2);
var otherStudent = MakeUser("other_student", 2);
var outsider = MakeUser("outsider", 2);
var unsupported = MakeUser("unsupported", 3);
db.Users.AddRange(teacher, otherTeacher, student, otherStudent, outsider, unsupported);
var alpha = new ClassRoom { ClassName = "Alpha" };
var beta = new ClassRoom { ClassName = "Beta" };
var hidden = new ClassRoom { ClassName = "Hidden" };
db.ClassRooms.AddRange(beta, alpha, hidden);
alpha.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
beta.ClassRoomsTeachers.Add(new() { Teachersid = teacher.Id });
hidden.ClassRoomsTeachers.Add(new() { Teachersid = otherTeacher.Id });
alpha.ClassRoomsStudents.Add(new() { Studentid = student.Id });
alpha.ClassRoomsStudents.Add(new() { Studentid = otherStudent.Id });
hidden.ClassRoomsStudents.Add(new() { Studentid = otherStudent.Id });
await db.SaveChangesAsync();
db.ChangeTracker.Clear();

var protector = new CredentialProtector(new EphemeralDataProtectionProvider(), TimeProvider.System);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddDbContext<TemanBicaraDbContext>(o => o.UseNpgsql(connection));
builder.Services.AddSingleton(protector);
builder.Services.AddScoped<CredentialAuthentication>();
builder.Services.AddAuthentication(BearerHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, BearerHandler>(BearerHandler.SchemeName, _ => { });
builder.Services.AddAuthorization();
builder.Services.AddOpenApi();
builder.Services.AddControllers().AddApplicationPart(typeof(ClassesController).Assembly);
builder.Services.AddMediatR(c => {
    c.RegisterServicesFromAssembly(typeof(TemanBicaraAPI.AssemblyMarker).Assembly);
    c.AddOpenBehavior(typeof(ValidationBehavior<,>));
});
builder.Services.AddValidatorsFromAssembly(typeof(TemanBicaraAPI.AssemblyMarker).Assembly);
await using var app = builder.Build();
app.UseAuthErrors();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapOpenApi();
await app.StartAsync();
using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
var assertions = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    assertions++;
}
void As(User? user)
{
    http.DefaultRequestHeaders.Authorization = user is null ? null : new AuthenticationHeaderValue("Bearer",
        protector.Issue(new(user.Id, user.UserName, user.Email, user.Password,
            user.Rolesid == 1 ? "Teacher" : user.Rolesid == 2 ? "Student" : "Unsupported",
            user.AuthVersion, user.EmailVerifiedAt, null)));
}
async Task Expect(HttpStatusCode status, HttpResponseMessage response, string message)
{
    using (response)
        Check(response.StatusCode == status, message + ": " + await response.Content.ReadAsStringAsync());
}

As(null);
await Expect(HttpStatusCode.Unauthorized, await http.GetAsync("/me/classes"), "Anonymous class listing");
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid");
await Expect(HttpStatusCode.Unauthorized, await http.GetAsync("/me/classes"), "Invalid bearer");
As(teacher);
var mine = (await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!;
Check(mine.Select(c => c.Id).SequenceEqual(new[] { alpha.Id, beta.Id }), "Teacher ownership or ordering");
Check(mine[0].StudentCount == 2 && mine[1].StudentCount == 0, "Student counts");
var spoofed = (await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes?userId=" + otherTeacher.Id))!;
Check(spoofed.Select(c => c.Id).SequenceEqual(mine.Select(c => c.Id)), "Query-string identity spoof");
As(student);
var joined = (await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!;
Check(joined.Length == 1 && joined[0].Id == alpha.Id, "Student membership isolation");
As(outsider);
Check((await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Length == 0, "Empty class list");
As(unsupported);
await Expect(HttpStatusCode.Forbidden, await http.GetAsync("/me/classes"), "Unsupported role");
Console.WriteLine($"PASS: GET /me/classes ({assertions} HTTP/database assertions).");

var beforeCreate = assertions;
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.PostAsJsonAsync("/classes", new { className = "Denied" }), "Anonymous create");
As(student);
await Expect(HttpStatusCode.Forbidden, await http.PostAsJsonAsync("/classes", new { className = "Denied" }), "Student create");
As(teacher);
foreach (var name in new string?[] { null, "", "   ", new('x', 256) })
    await Expect(HttpStatusCode.BadRequest, await http.PostAsJsonAsync("/classes", new { className = name }), "Invalid class name");
using (var created = await http.PostAsJsonAsync("/classes", new { className = "  New Class  ", teacherId = otherTeacher.Id }))
{
    Check(created.StatusCode == HttpStatusCode.Created, "Create status");
    var room = (await created.Content.ReadFromJsonAsync<ClassSummaryDto>())!;
    Check(room.Id > 0 && room.ClassName == "New Class" && room.StudentCount == 0, "Created class response");
    Check(await db.ClassRoomsTeachers.AnyAsync(m => m.ClassRoomsid == room.Id && m.Teachersid == teacher.Id), "Creator membership");
    Check(!await db.ClassRoomsTeachers.AnyAsync(m => m.ClassRoomsid == room.Id && m.Teachersid == otherTeacher.Id), "Creator spoofing");
    Check((await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Any(c => c.Id == room.Id), "Created class absent from listing");
}
await Expect(HttpStatusCode.Conflict, await http.PostAsJsonAsync("/classes", new CreateClassBody("New Class")), "Duplicate class name");
var duplicateResponses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
    http.PostAsJsonAsync("/classes", new CreateClassBody("Concurrent Class"))));
Check(duplicateResponses.Count(r => r.StatusCode == HttpStatusCode.Created) == 1 &&
    duplicateResponses.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1, "Concurrent duplicate create");
foreach (var response in duplicateResponses) response.Dispose();
Check(await db.ClassRooms.CountAsync(c => c.ClassName == "Concurrent Class") == 1, "Duplicate class persisted");
await db.Database.ExecuteSqlRawAsync("""
    CREATE FUNCTION reject_test_class_teacher() RETURNS trigger LANGUAGE plpgsql AS $$
    BEGIN
        IF EXISTS (SELECT 1 FROM class_rooms WHERE id = NEW.class_roomsid AND class_name = 'Rollback Class') THEN
            RAISE EXCEPTION 'Test membership failure';
        END IF;
        RETURN NEW;
    END $$;
    CREATE TRIGGER reject_test_class_teacher BEFORE INSERT ON class_rooms_teachers
        FOR EACH ROW EXECUTE FUNCTION reject_test_class_teacher();
    """);
await Expect(HttpStatusCode.ServiceUnavailable, await http.PostAsJsonAsync("/classes", new CreateClassBody("Rollback Class")), "Membership insert failure");
Check(!await db.ClassRooms.AnyAsync(c => c.ClassName == "Rollback Class"), "Class creation was not atomic");
await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_test_class_teacher ON class_rooms_teachers; DROP FUNCTION reject_test_class_teacher();");
Console.WriteLine($"PASS: POST /classes ({assertions - beforeCreate} HTTP/database assertions).");

var beforeStudents = assertions;
var rosterPath = $"/classes/{alpha.Id}/students";
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.GetAsync(rosterPath), "Anonymous roster");
As(student);
await Expect(HttpStatusCode.Forbidden, await http.GetAsync(rosterPath), "Student reading roster");
As(otherTeacher);
using (var denied = await http.GetAsync(rosterPath))
{
    Check(denied.StatusCode == HttpStatusCode.NotFound, "Unrelated teacher reading roster");
    Check((await denied.Content.ReadAsStringAsync()).Contains("class_not_found"), "Inaccessible class error contract");
}
As(teacher);
var students = (await http.GetFromJsonAsync<ClassStudentDto[]>(rosterPath))!;
Check(students.Select(s => s.Id).SequenceEqual(new[] { otherStudent.Id, student.Id }), "Roster membership/order");
Check(students.All(s => s.JoinedAt.Kind == DateTimeKind.Utc), "Roster timestamp timezone");
using (var response = await http.GetAsync(rosterPath))
{
    var json = await response.Content.ReadAsStringAsync();
    Check(json.Contains("username") && json.Contains("joinedAt") && !json.Contains("password", StringComparison.OrdinalIgnoreCase)
        && !json.Contains("email", StringComparison.OrdinalIgnoreCase), "Roster public fields");
}
Check((await http.GetFromJsonAsync<ClassStudentDto[]>($"/classes/{beta.Id}/students"))!.Length == 0, "Empty roster");
await Expect(HttpStatusCode.NotFound, await http.GetAsync($"/classes/{hidden.Id}/students?userId={otherTeacher.Id}"), "Roster identity spoof");
await Expect(HttpStatusCode.NotFound, await http.GetAsync("/classes/9223372036854775807/students"), "Missing class roster");
await Expect(HttpStatusCode.BadRequest, await http.GetAsync("/classes/0/students"), "Invalid class ID");
db.ClassRoomsTeachers.Add(new ClassRoomsTeacher { ClassRoomsid = beta.Id, Teachersid = otherTeacher.Id });
await db.SaveChangesAsync();
db.ChangeTracker.Clear();
As(otherTeacher);
Check((await http.GetFromJsonAsync<ClassStudentDto[]>($"/classes/{beta.Id}/students"))!.Length == 0, "Second teacher access");
Console.WriteLine($"PASS: GET /classes/{{classId}}/students ({assertions - beforeStudents} HTTP/database assertions).");

var beforeRemoval = assertions;
var retainedSession = new Session { Usersid = otherStudent.Id };
retainedSession.EventLogs.Add(new EventLog { EventType = "asset_selected", Payload = "{}" });
db.Sessions.Add(retainedSession);
db.Assets.Add(new Asset { AssetName = "Test picture", DefaultName = "Test picture", SourceType = "custom", Usersid = otherStudent.Id });
await db.SaveChangesAsync();
db.ChangeTracker.Clear();
var removePath = $"/classes/{alpha.Id}/students/{otherStudent.Id}";
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.DeleteAsync(removePath), "Anonymous removal");
As(student);
await Expect(HttpStatusCode.Forbidden, await http.DeleteAsync(removePath), "Student removing classmate");
As(otherTeacher);
await Expect(HttpStatusCode.NotFound, await http.DeleteAsync(removePath), "Unrelated teacher removal");
Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == alpha.Id && m.Studentid == otherStudent.Id), "Unauthorized removal persisted");
As(teacher);
await Expect(HttpStatusCode.BadRequest, await http.DeleteAsync($"/classes/0/students/{otherStudent.Id}"), "Invalid removal class ID");
await Expect(HttpStatusCode.BadRequest, await http.DeleteAsync($"/classes/{alpha.Id}/students/{Guid.Empty}"), "Empty student UUID");
await Expect(HttpStatusCode.NotFound, await http.DeleteAsync($"/classes/9223372036854775807/students/{otherStudent.Id}"), "Missing removal class");
var removals = await Task.WhenAll(http.DeleteAsync(removePath), http.DeleteAsync(removePath));
Check(removals.All(r => r.StatusCode == HttpStatusCode.NoContent), "Concurrent removal must be idempotent");
foreach (var response in removals) response.Dispose();
Check(!await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == alpha.Id && m.Studentid == otherStudent.Id), "Membership remained");
Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == hidden.Id && m.Studentid == otherStudent.Id), "Other class membership deleted");
Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == alpha.Id && m.Studentid == student.Id), "Other student's membership deleted");
Check(await db.Users.AnyAsync(u => u.Id == otherStudent.Id) && await db.ClassRooms.AnyAsync(c => c.Id == alpha.Id), "Account or class deleted");
Check(await db.Sessions.AnyAsync(s => s.Id == retainedSession.Id) && await db.EventLogs.AnyAsync(e => e.Sessionsid == retainedSession.Id)
    && await db.Assets.AnyAsync(a => a.Usersid == otherStudent.Id), "Activity or assets deleted");
await Expect(HttpStatusCode.NoContent, await http.DeleteAsync(removePath), "Repeated removal");
await Expect(HttpStatusCode.NoContent, await http.DeleteAsync($"/classes/{alpha.Id}/students/{Guid.NewGuid()}"), "Already absent membership");
Check((await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Single(c => c.Id == alpha.Id).StudentCount == 1, "Class count not updated");
Check((await http.GetFromJsonAsync<ClassStudentDto[]>(rosterPath))!.Select(s => s.Id).SequenceEqual(new[] { student.Id }), "Roster not updated");
Console.WriteLine($"PASS: DELETE /classes/{{classId}}/students/{{studentId}} ({assertions - beforeRemoval} HTTP/database assertions).");

var beforeLeave = assertions;
db.ClassRoomsStudents.Add(new ClassRoomsStudent { ClassRoomsid = beta.Id, Studentid = student.Id });
var studentSession = new Session { Usersid = student.Id };
studentSession.EventLogs.Add(new EventLog { EventType = "message_completed", Payload = "{}" });
db.Sessions.Add(studentSession);
db.Assets.Add(new Asset { AssetName = "Student picture", DefaultName = "Student picture", SourceType = "custom", Usersid = student.Id });
await db.SaveChangesAsync();
db.ChangeTracker.Clear();
var leavePath = $"/me/classes/{alpha.Id}";
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.DeleteAsync(leavePath), "Anonymous leave");
As(teacher);
await Expect(HttpStatusCode.Forbidden, await http.DeleteAsync(leavePath), "Teacher leave");
Check(await db.ClassRoomsTeachers.AnyAsync(t => t.ClassRoomsid == alpha.Id && t.Teachersid == teacher.Id), "Teacher membership deleted");
As(outsider);
await Expect(HttpStatusCode.NoContent, await http.DeleteAsync(leavePath + "?userId=" + student.Id), "Absent member leave");
Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == alpha.Id && m.Studentid == student.Id), "Leave identity spoofing");
As(student);
await Expect(HttpStatusCode.BadRequest, await http.DeleteAsync("/me/classes/0"), "Invalid leave class ID");
var leaves = await Task.WhenAll(http.DeleteAsync(leavePath), http.DeleteAsync(leavePath));
Check(leaves.All(r => r.StatusCode == HttpStatusCode.NoContent), "Concurrent leave must be idempotent");
foreach (var response in leaves) response.Dispose();
Check(!await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == alpha.Id && m.Studentid == student.Id), "Student remained in class");
Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == beta.Id && m.Studentid == student.Id), "Other joined class deleted");
Check(await db.ClassRoomsStudents.AnyAsync(m => m.ClassRoomsid == hidden.Id && m.Studentid == otherStudent.Id), "Another student affected");
Check(await db.Users.AnyAsync(u => u.Id == student.Id) && await db.ClassRooms.AnyAsync(c => c.Id == alpha.Id), "Leave deleted account/class");
Check(await db.Sessions.AnyAsync(s => s.Id == studentSession.Id) && await db.EventLogs.AnyAsync(e => e.Sessionsid == studentSession.Id)
    && await db.Assets.AnyAsync(a => a.Usersid == student.Id), "Leave deleted activity/assets");
Check((await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Select(c => c.Id).SequenceEqual(new[] { beta.Id }), "Joined class list stale after leave");
await Expect(HttpStatusCode.NoContent, await http.DeleteAsync(leavePath), "Repeated leave");
await Expect(HttpStatusCode.NoContent, await http.DeleteAsync("/me/classes/9223372036854775807"), "Unknown class leave");
As(teacher);
Check((await http.GetFromJsonAsync<ClassSummaryDto[]>("/me/classes"))!.Single(c => c.Id == alpha.Id).StudentCount == 0, "Count stale after leave");
Check((await http.GetFromJsonAsync<ClassStudentDto[]>(rosterPath))!.Length == 0, "Roster stale after leave");
Console.WriteLine($"PASS: DELETE /me/classes/{{classId}} ({assertions - beforeLeave} HTTP/database assertions).");
Console.WriteLine($"PASS: {assertions} class endpoint assertions against isolated PostgreSQL.");

var beforePendingDelete = assertions;
var beforeScaffolds = await PendingSnapshot(db);
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.DeleteAsync($"/classes/{alpha.Id}"), "Anonymous delete scaffold");
As(student);
await Expect(HttpStatusCode.Forbidden, await http.DeleteAsync($"/classes/{alpha.Id}"), "Student delete scaffold");
As(otherTeacher);
await Expect(HttpStatusCode.NotFound, await http.DeleteAsync($"/classes/{alpha.Id}"), "Unrelated teacher delete scaffold");
As(teacher);
await Expect(HttpStatusCode.BadRequest, await http.DeleteAsync("/classes/0"), "Invalid scaffold class ID");
await Pending(await http.DeleteAsync($"/classes/{alpha.Id}"), "Delete class scaffold");
await Pending(await http.DeleteAsync($"/classes/{alpha.Id}"), "Repeated delete scaffold");
Check(await PendingSnapshot(db) == beforeScaffolds, "Delete scaffold changed stored data");
Console.WriteLine($"PASS: DELETE /classes/{{classId}} scaffold ({assertions - beforePendingDelete} assertions).");

var beforeJoinCode = assertions;
var codePath = $"/classes/{alpha.Id}/join-code";
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.PostAsync(codePath, null), "Anonymous join-code scaffold");
As(student);
await Expect(HttpStatusCode.Forbidden, await http.PostAsync(codePath, null), "Student join-code scaffold");
As(otherTeacher);
await Expect(HttpStatusCode.NotFound, await http.PostAsync(codePath, null), "Unrelated teacher join-code scaffold");
As(teacher);
await Expect(HttpStatusCode.BadRequest, await http.PostAsync("/classes/0/join-code", null), "Invalid join-code class ID");
await Pending(await http.PostAsync(codePath, null), "Join-code scaffold");
await Pending(await http.PostAsync(codePath, null), "Repeated join-code scaffold");
Check(await PendingSnapshot(db) == beforeScaffolds, "Join-code scaffold changed stored data");
Console.WriteLine($"PASS: POST /classes/{{classId}}/join-code scaffold ({assertions - beforeJoinCode} assertions).");

var beforeJoin = assertions;
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.PostAsJsonAsync("/me/classes/join", new { code = "EXAMPLE" }), "Anonymous join scaffold");
As(teacher);
await Expect(HttpStatusCode.Forbidden, await http.PostAsJsonAsync("/me/classes/join", new { code = "EXAMPLE" }), "Teacher join scaffold");
As(student);
await Pending(await http.PostAsync("/me/classes/join", null), "Empty provisional join payload");
await Pending(await http.PostAsJsonAsync("/me/classes/join", new { code = "EXAMPLE", userId = otherStudent.Id }), "Provisional join payload");
await Pending(await http.PostAsJsonAsync("/me/classes/join", new { differentField = "not a final schema" }), "Undefined join fields");
await Expect(HttpStatusCode.BadRequest, await http.PostAsync("/me/classes/join",
    new StringContent("{", System.Text.Encoding.UTF8, "application/json")), "Malformed provisional join JSON");
Check(await PendingSnapshot(db) == beforeScaffolds, "Join scaffold changed membership or other stored data");
Console.WriteLine($"PASS: POST /me/classes/join scaffold ({assertions - beforeJoin} assertions).");

var beforeSummary = assertions;
var summaryPath = $"/classes/{alpha.Id}/activity-summary";
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.GetAsync(summaryPath), "Anonymous report scaffold");
As(student);
await Expect(HttpStatusCode.Forbidden, await http.GetAsync(summaryPath), "Student report scaffold");
As(otherTeacher);
await Expect(HttpStatusCode.NotFound, await http.GetAsync(summaryPath), "Unrelated teacher report scaffold");
As(teacher);
await Expect(HttpStatusCode.BadRequest, await http.GetAsync("/classes/0/activity-summary"), "Invalid report class ID");
await Pending(await http.GetAsync(summaryPath), "Report scaffold must not fabricate statistics");
Check(await PendingSnapshot(db) == beforeScaffolds, "Report scaffold changed stored data");
Console.WriteLine($"PASS: GET /classes/{{classId}}/activity-summary scaffold ({assertions - beforeSummary} assertions).");

var beforeSync = assertions;
As(null);
await Expect(HttpStatusCode.Unauthorized, await http.PostAsync("/sync/batches", null), "Anonymous sync scaffold");
As(unsupported);
await Expect(HttpStatusCode.Forbidden, await http.PostAsync("/sync/batches", null), "Unknown role sync scaffold");
As(student);
await Pending(await http.PostAsync("/sync/batches", null), "Empty provisional batch");
await Pending(await http.PostAsJsonAsync("/sync/batches", new { sessions = new[] { new { userId = otherStudent.Id } } }), "Provisional batch must not accept records");
await Pending(await http.PostAsJsonAsync("/sync/batches", new { differentField = "not a final schema" }), "Undefined batch fields");
await Expect(HttpStatusCode.BadRequest, await http.PostAsync("/sync/batches",
    new StringContent("{", System.Text.Encoding.UTF8, "application/json")), "Malformed provisional sync JSON");
As(teacher);
await Pending(await http.PostAsJsonAsync("/sync/batches", new { }), "Teacher provisional sync eligibility");
Check(await PendingSnapshot(db) == beforeScaffolds, "Sync scaffold persisted or acknowledged data");
Console.WriteLine($"PASS: POST /sync/batches scaffold ({assertions - beforeSync} assertions).");

var beforeMetadata = assertions;
using (var openApi = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("/openapi/v1.json")))
{
    var paths = openApi.RootElement.GetProperty("paths");
    foreach (var (path, method) in new[] {
        ("/classes/{classId}", "delete"), ("/classes/{classId}/join-code", "post"),
        ("/me/classes/join", "post"), ("/classes/{classId}/activity-summary", "get"), ("/sync/batches", "post") })
    {
        var responses = paths.GetProperty(path).GetProperty(method).GetProperty("responses");
        Check(responses.TryGetProperty("501", out _), "Scaffold missing explicit 501 metadata: " + path);
        Check(!responses.EnumerateObject().Any(response => response.Name.StartsWith('2')), "Scaffold advertises success: " + path);
    }
}
Console.WriteLine($"PASS: scaffold OpenAPI metadata ({assertions - beforeMetadata} assertions).");
Console.WriteLine($"PASS: {assertions} total class/scaffold/OpenAPI assertions against isolated PostgreSQL.");

async Task Pending(HttpResponseMessage response, string message)
{
    using (response)
    {
        Check(response.StatusCode == HttpStatusCode.NotImplemented, message + " must return 501");
        var error = await response.Content.ReadFromJsonAsync<ApiError>();
        Check(error?.Code == "contract_pending", message + " must identify pending contract");
    }
}

async Task<string> PendingSnapshot(TemanBicaraDbContext database)
{
    return System.Text.Json.JsonSerializer.Serialize(new
    {
        Classes = await database.ClassRooms.AsNoTracking().OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.ClassName, c.CreatedAt, c.UpdatedAt }).ToArrayAsync(),
        Teachers = await database.ClassRoomsTeachers.AsNoTracking().OrderBy(m => m.ClassRoomsid).ThenBy(m => m.Teachersid)
            .Select(m => new { m.ClassRoomsid, m.Teachersid, m.JoinedAt }).ToArrayAsync(),
        Students = await database.ClassRoomsStudents.AsNoTracking().OrderBy(m => m.ClassRoomsid).ThenBy(m => m.Studentid)
            .Select(m => new { m.ClassRoomsid, m.Studentid, m.JoinedAt }).ToArrayAsync(),
        Users = await database.Users.AsNoTracking().OrderBy(u => u.Id)
            .Select(u => new { u.Id, u.AuthVersion, u.Rolesid, u.UpdatedAt }).ToArrayAsync(),
        Assets = await database.Assets.AsNoTracking().OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.AssetName, a.DefaultName, a.SourceType, a.Usersid, a.CreatedAt, a.UpdatedAt }).ToArrayAsync(),
        Sessions = await database.Sessions.AsNoTracking().OrderBy(s => s.Id)
            .Select(s => new { s.Id, s.Usersid, s.StartedAt, s.EndedAt, s.CreatedAt, s.UpdatedAt }).ToArrayAsync(),
        Events = await database.EventLogs.AsNoTracking().OrderBy(e => e.Id)
            .Select(e => new { e.Id, e.Sessionsid, e.EventType, e.Payload, e.CreatedAt, e.UpdatedAt, e.ReceivedAt }).ToArrayAsync()
    });
}

await app.StopAsync();

sealed class ClassTestDatabase(DbContextOptions<TemanBicaraDbContext> options) : TemanBicaraDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        foreach (var annotation in modelBuilder.Model.GetAnnotations().Where(a =>
            a.Name.StartsWith("Npgsql:Enum:") || a.Name.StartsWith("Npgsql:PostgresExtension:")).ToArray())
            modelBuilder.Model.RemoveAnnotation(annotation.Name);
    }
}
