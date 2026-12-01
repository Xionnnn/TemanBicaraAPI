# Class join codes

Implemented December 1, 2026 from the supplied activity diagram, Membuat kode
gabung ke kelas (November 28, 2026). The diagram confirms reuse of an active code,
creation when absent/expired, a ten-minute lifetime, explicit replacement, and
closing the modal without revoking the code. Each class has one teacher, as
confirmed separately. These routes are implemented in the backend and connected
to the sibling frontend's Teacher code dialog and Student join form.

## Teacher: obtain or replace a code

`POST /classes/{classId}/join-code`

Requires the authenticated Teacher who owns the class. Omit the body or send
`{ "regenerate": false }` to obtain the active code. If none exists or its expiry
has been reached, the server creates one. Reopening the modal never extends an
active code's expiry. Send `{ "regenerate": true }` for the create-new action;
this replaces even an unexpired code and starts another ten-minute period.
There is no request when the modal closes.

Success is `200 OK` with `Cache-Control: no-store`. Illustrative response:

```json
{
  "classId": 42,
  "code": "ABCD2345",
  "expiresAt": "2026-12-01T03:10:00+00:00",
  "serverTime": "2026-12-01T03:00:00+00:00"
}
```

Both timestamps are UTC. The frontend can derive the initial remaining duration
from `expiresAt - serverTime` and reduce it by elapsed time. The server checks
expiry independently; a device countdown does not authorize joining.

Regeneration takes effect when the transaction commits. After a network failure,
obtain the current code with `regenerate: false` before considering another
replacement. Repeated explicit regeneration intentionally creates another code;
concurrent replacements serialize, and the last committed code is active.

## Student: join using a code

`POST /me/classes/join`

Requires an authenticated Student and an `application/json` body:

```json
{ "code": "ABCD2345" }
```

Success is `200 OK` with the existing class-summary shape, for example:

```json
{ "id": 42, "className": "Kelas A", "studentCount": 2 }
```

The server chooses the student UUID from the bearer identity. It trims surrounding
whitespace and accepts lowercase code input. Valid input has eight characters
from `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`. A student may join multiple classes.

A valid code supports multiple students until it expires or is replaced. A
repeated/concurrent join with a valid code succeeds without duplicating membership
or changing its original `joined_at`. Leaving and later rejoining creates a new
membership timestamp. Even an existing member must supply a currently valid code
to call this operation. Joining changes membership only; it does not upload or
delete personal accounts, pictures, sessions, or activity.

Student joins are limited to 60 requests per minute per authenticated UUID,
including invalid attempts and repeated credentials for that account. Different
accounts on the same IP have separate budgets. This policy does not limit class
listing or teacher code retrieval. Counters are held per API process; multiple
instances do not share a global budget. Authentication and authorization run
before the limiter so the partition uses the verified UUID.

## Errors

| Status/code | Meaning |
| --- | --- |
| `401` | Missing, invalid, or revoked credential. |
| `403` | Wrong account role. |
| `400 invalid_input` | Invalid class ID, code format, or request fields. Malformed JSON also returns 400. |
| `400 invalid_class_code` | Unknown, replaced, expired, or deleted-class code; also a class with invalid teacher ownership. No membership is added. |
| `404 class_not_found` | Teacher requested an absent or inaccessible class. |
| `409 class_teacher_conflict` | Teacher code issuance encountered legacy multiple-teacher ownership. |
| `415` | Student join request does not use the required JSON media type. |
| `429 rate_limited` | Student exceeded the join budget; `Retry-After: 60`. |
| `503 join_code_unavailable` | Issuance could not choose a unique code after bounded collision retries. |
| `503 service_unavailable` | Unexpected storage/server failure; the transaction rolls back. |

Errors use the existing `ApiError` or field-validation envelope. Role errors may
have an empty body; clients must handle status codes as well as JSON.

## Storage and concurrency

Eight random characters, the alphabet, wire field names, duplicate-join behavior,
rate limit, and error names are implementation choices made for this task. The
diagram specifies the ten-minute lifecycle, not these wire/storage details. The
old five-minute `CONTOH` frontend preview is not the API contract.

Apply `TemanBicaraAPI.MobileAPI/Database/004-class-join-codes.sql` after
`003-single-class-teacher.sql` through the existing deployment process. The
application does not run either migration automatically. Do not rerun the
empty-database-only `001-auth.sql` on a populated database.

The Cold schema gains `public.class_join_codes`: one row per `class_roomsid`, a
unique code, `issued_at`, and `expires_at` as `timestamptz`. Its class foreign key
uses `ON DELETE CASCADE`. The Hot SQLite schema and existing membership timestamps
remain unchanged. This is an additive Cold ERD extension, not a rename of an
existing field. Codes are recoverable so an owner can retrieve the same active
code after an API restart. Keep them out of logs. RLS is enabled, with public,
Supabase `anon`, and `authenticated` access revoked. The trusted API database
identity needs appropriate table privileges and RLS access, consistent with the
existing server database setup. The SQL is transactional and rerunnable.

Generation uses `RandomNumberGenerator.GetString`; codes omit 0, 1, I, and O.
Issuance locks the parent class and teacher association, rechecks ownership, then
reuses or replaces its row in one transaction. A unique index prevents two
classes from holding the same current code. PostgreSQL/EF savepoint retries handle
random collisions without invalidating the old code on failure.

Joining looks up the candidate class, locks the parent, and rechecks the current
code, expiry, and teacher count after waiting. This shares the parent lock order
with issuance and deletion: an old code cannot authorize a join after a committed
replacement or deletion. Duplicate membership insertion uses a parameterized
`ON CONFLICT DO NOTHING`. The pre-existing `joined_at` column is a timestamp without
time zone and receives an explicitly typed UTC-convention value.

## Verification

Run the isolated PostgreSQL HTTP suite using the instructions in
[Class endpoints](ClassEndpoints.md). It tests real bearer authentication,
ownership, request validation, persistence, precise expiry boundaries using an
injectable clock, active-code reuse, regeneration, simultaneous opens/replacements,
collision retries/rollback, duplicate joins, membership timestamps, current lists,
and injected persistence failures. Lock-controlled tests cover replacement,
expiry, deletion, and ownership changes while requests wait. Migration checks
create the table from SQL, rerun it without losing codes, verify RLS, and exercise
class-deletion cleanup and rollback. Separate authentication regression checks
use their own local database and loopback SMTP capture.

These checks do not apply migrations to the shared Cold DB, verify hosted database
permissions, or establish native UI behavior. The sibling frontend documents its
integration checks separately. Deploying the schema remains a separate step.

December 1 results: 348 class/scaffold/OpenAPI assertions and 122 authentication
regression assertions passed against separate isolated local databases. The class
total includes 65 issuance checks, 147 join checks, and 38 deletion/ownership checks.
