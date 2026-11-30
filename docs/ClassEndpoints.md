# Class endpoints

Implemented November 30, 2026. These endpoints use the existing class and
membership tables. No schema migration is required. The sibling frontend now calls
all five endpoints from its teacher and student class screens. Join codes, class
deletion, and reports remain unavailable in those account-backed flows.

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

### List my classes

Teachers receive classes linked through `class_rooms_teachers`; students receive
classes linked through `class_rooms_students`. Results are ordered by class name,
then class ID. An account without classes receives `[]`.

Response shape, with illustrative values:

```json
[{ "id": 42, "className": "Kelas A", "studentCount": 2 }]
```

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

## Errors

- `401`: missing, invalid, or revoked credential.
- `403`: caller role cannot perform the operation.
- `400`: invalid input, including nonpositive class IDs or an empty student UUID.
- `404 class_not_found`: teacher has no access to the requested class.
- `409 class_name_exists`: class name violates existing database uniqueness.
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

## Deferred contracts

Class deletion needs a decision on deleting the class versus unlinking one teacher.
Join codes need expiry, renewal, and storage rules. Reports need an agreed counting
metric and time/membership scope. Synchronization needs ID mapping, batch validation,
acknowledgment, and conflict/retry contracts. These operations now have
[prepared route/handler scaffolds](PendingEndpoints.md) returning `501 contract_pending`;
their business behavior is not implemented and they perform no mutations.
The frontend academic-year field remains unresolved.
