# Class endpoints

December 3, 2026: the endpoints use the approved nine-table Cold schema without
additional class-code storage or a unique single-teacher index. The former
`003`/`004` SQL migrations were retired. Class creation assigns one Teacher;
issuance/deletion/reports reject ambiguous ownership in existing data. Codes are
stored in a process-local singleton and expire after ten minutes or an API restart.
See [Class join codes](ClassJoinCodes.md) for the single-instance limit and unchanged
wire contract. The FE remains connected. Activity summaries are documented in
[Activity reports](ActivityReports.md). UUID batch sync was implemented December 4;
see [Synchronization](Synchronization.md). Older dated
verification results below refer to the implementation tested on those dates.

All requests require `Authorization: Bearer <credential>` from the existing
authentication flow. The server derives the caller UUID and current role from
authentication. Client-supplied teacher/user IDs cannot select another account.
Responses use camelCase JSON.

## Operations

| Method and route | Caller | Success |
| --- | --- | --- |
| `GET /me/classes` | Teacher or Student | `200`, array of class summaries |
| `POST /classes` | Teacher | `201`, created class summary |
| `GET /classes/{classId}/students` | Teacher linked to this class | `200`, array of students |
| `DELETE /classes/{classId}/students/{studentId}` | Teacher linked to this class | `204`, membership absent |
| `DELETE /me/classes/{classId}` | Student | `204`, own membership absent |
| `DELETE /classes/{classId}` | The class's Teacher | `204`, class and its memberships deleted |
| `POST /classes/{classId}/join-code` | The class's Teacher | `200`, active code, expiry, server time |
| `POST /me/classes/join` | Student | `200`, joined class summary |
| `GET /classes/{classId}/activity-summary` | The class's Teacher | `200`, current students and word-usage statistics |

### List my classes

Teachers receive classes linked through `class_rooms_teachers`; students receive
classes linked through `class_rooms_students`. Results are ordered by class name,
then class ID. An account without classes receives `[]`.

Response shape, with illustrative values:

```json
[{ "id": 42, "className": "Kelas A", "studentCount": 2, "createdAt": "2026-12-10T03:00:00Z" }]
```

`createdAt` is the class's `class_rooms.created_at`, serialized as UTC. The mobile
class lists use its year as the creation year, including after a student joins.

Class IDs are the existing server `long` IDs. Student counts reflect current
membership. There is no academic-year field in the existing schema; this API
does not derive one from `created_at`.

### Create a class

Request:

```json
{ "className": "Kelas A" }
```

The name is required, must contain non-whitespace text, and may contain at most
255 characters before trimming. The stored name has surrounding whitespace
removed. Existing database uniqueness for `class_name` is preserved; duplicate
names return `409` with code `class_name_exists`.

The class and the authenticated teacher's membership are inserted with one
`SaveChangesAsync` transaction. A membership insert failure rolls back the class.
The `201` body has the class-summary shape above, with `studentCount: 0`.

### List students

The caller must be a Teacher linked to the requested class. A missing class or
one outside the teacher's membership returns the same `404 class_not_found`
response. Results are ordered by username, then UUID. Empty classes return `[]`.

Response shape, with illustrative values:

```json
[
  {
    "id": "00000000-0000-4000-8000-000000000001",
    "username": "siswa_contoh",
    "joinedAt": "2026-11-30T00:00:00Z"
  }
]
```

`joinedAt` represents the existing UTC membership timestamp. The response does
not include email addresses, password hashes, credentials, or activity reports.

### Remove a student

Deletes only the selected row in `class_rooms_students`. The teacher's class
membership is checked before removal and included in the deletion predicate.
Accounts, sessions, events, assets, the class, and other memberships are preserved.

An already absent membership returns `204`, including repeated/concurrent
requests. The teacher must still have access to the class; otherwise the response
is `404 class_not_found`. No request body is required.

### Leave a class

Deletes only the authenticated student's membership in the selected class.
It preserves the account, activity, assets, class, and all other memberships.
An absent membership, including an unknown class, returns `204`; this endpoint
does not disclose whether an unrelated class exists. No request body is required.

### Delete a class

Confirmed December 1: a class has one teacher, and deleting it removes the entire
class. A teacher may own multiple classes. The authenticated teacher must be linked
to the requested class; a caller cannot choose another teacher through JSON or query
parameters. No request body is required.

The handler locks the parent class and its teacher association in one transaction,
checks ownership, deletes all student and teacher memberships for that class, then
deletes the class itself. It returns `204` with no body only after commit. A failure
rolls back all deletions. Account records, assets, sessions, event logs, other classes,
and their memberships remain intact. The process-local join code is removed only
after the deletion commits; a failed deletion leaves it available. Membership
removal is explicit, so deletion does not depend on the existing foreign keys
using `ON DELETE CASCADE`.

Missing, already deleted, or inaccessible classes return `404 class_not_found`.
Two concurrent deletes commit once: one receives `204`, the other `404`. Locking
the teacher association prevents an earlier owner check from authorizing deletion
after ownership changed. A legacy class with multiple associated teachers returns
`409 class_teacher_conflict` and remains unchanged.

### Ownership under the approved schema

The approved composite key on `class_rooms_teachers` is retained without adding a
unique index on `class_roomsid`. Class creation inserts exactly one Teacher
membership atomically. Issuance, deletion and reporting verify that there is one
current Teacher; ambiguous external/legacy data returns `409` rather than silently
choosing an owner. The API has no endpoint that adds another Teacher to a class.
No schema migration is required or applied automatically. The former `003`/`004`
proposal was removed; do not rerun `001-auth.sql` on populated databases.

## Errors

- `401`: missing, invalid, or revoked credential.
- `403`: caller role cannot perform the operation.
- `400`: invalid input, including nonpositive class IDs or an empty student UUID.
- `404 class_not_found`: teacher has no access to the requested class.
- `409 class_name_exists`: class name violates existing database uniqueness.
- `409 class_teacher_conflict`: deletion or code issuance encountered legacy multiple-teacher data.
- `400 invalid_class_code`: student supplied an unknown, expired, replaced, or unusable code.
- `429 rate_limited`: student exhausted the per-account join budget; retry after 60 seconds.
- `503 service_unavailable`: an unexpected server/storage failure.

Routes require numeric class IDs and UUID student IDs. Nonmatching route formats
return `404`. Validation uses the existing `invalid_input` response with field
errors. Role authorization uses ASP.NET Core's `403` response; callers should
handle its status even when it has no JSON body.

## Verification

Run only against a dedicated local test database; the suite deletes and recreates
the database named below and rejects non-loopback hosts or other database names:

```powershell
$env:TEMANBICARA_CLASS_TEST_DB = 'Host=127.0.0.1;Port=55439;Database=temanbicara_class_tests;Username=postgres'
dotnet run --project tests/ClassChecks/ClassChecks.csproj --no-launch-profile
```

Use your isolated PostgreSQL test server's connection settings. Do not substitute
the application Cold DB connection. The fixture omits Supabase-managed extensions
and creates the application tables through EF Core.

November 30 verification: 70 assertions passed against a temporary PostgreSQL 18
cluster listening on loopback. Requests traversed HTTP routing, real bearer
authentication, authorization, MediatR validation, handlers, and PostgreSQL.
Checks include account isolation, malformed field values, empty lists, concurrent
duplicate creation/removal/leave, transaction rollback, and preservation of accounts,
activity, assets, and unrelated memberships. The existing authentication suite
also passed 122 assertions using a separate test database in that cluster.
These checks do not verify the shared Supabase deployment or Android integration.

December 1 verification: 154 HTTP/PostgreSQL/OpenAPI assertions passed, including
35 class-deletion/migration assertions. Checks cover owner authorization, invalid
IDs, full removal of populated classes and memberships, preserved personal data,
rollback after an injected parent-delete failure, concurrent deletion, ownership
changes during deletion, and foreign keys configured with `NO ACTION`. Migration
checks cover repeat application without data changes, refusal of ambiguous legacy
ownership, incorrect existing index definitions, and rejection of a second teacher.
These checks used a dedicated local database, not the shared Cold DB. The 122
authentication regression assertions also passed, and the solution built with
zero warnings/errors.

December 1 class-code verification: 348 assertions passed after adding issuance,
joining, and their migration. This includes 65 issuance checks, 147 join/race/rate
checks, and 38 deletion/ownership checks with stored codes included in rollback
snapshots. The separate authentication suite passed 122 regression assertions.
See [Class join codes](ClassJoinCodes.md) for the exercised scenarios and limits.

December 1 activity-report verification: 370 class/scaffold/OpenAPI checks passed,
including 29 report/parser/privacy assertions and 39 deletion/ownership checks.
The separate auth suite passed 122 regressions. Reports were checked for precise
counting, current-membership boundaries, concurrency, cancellation, empty data,
and preservation of stored records. The solution built with zero warnings/errors.

## Deferred contracts

Synchronization now uses the [UUID batch contract](Synchronization.md), with
transactional commit and empty-204 acknowledgment. It adds no technical Cold table;
out-of-order multi-device asset requests remain limited without tombstones.
The report uses `message_completed` occurrences for
current students, starting at their current membership's joined_at, as confirmed in
[Activity reports](ActivityReports.md).
The frontend academic-year field remains unresolved.

December 3 schema-preserving verification: 384 isolated class/runtime/API
assertions passed against the nine-table fixture without a class-code table or
unique owner index. The separate authentication suite passed 127 assertions, and
22 FE class-contract tests passed. The solution built with zero warnings/errors.
See [Class join codes](ClassJoinCodes.md) for restart, capacity and single-instance
limits. No configured application database or Supabase database was modified.
