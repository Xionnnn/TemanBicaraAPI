# Class join codes

December 3, 2026 schema alignment: codes now live only in the API process. The
approved nine-table schema is unchanged; the former `003`/`004` migrations and
join-code EF entity were removed. Restarting the API invalidates its codes. Run
one API instance for this implementation; requests across separate instances do
not share codes. Endpoint request/response shapes are unchanged.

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
{ "id": 42, "className": "Kelas A", "studentCount": 2, "createdAt": "2026-12-10T03:00:00Z" }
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

The approved Cold schema is used as-is. No table, column or index is added for
join codes, and no migration runs during application startup. The generated
teacher membership mapping's former unique index is removed by the explicit
schema-compatibility partial configuration. Existing class creation writes one
Teacher membership. Deletion, issuance and reports reject ambiguous multi-teacher
records instead of silently choosing an owner; direct external database writes
are not constrained by an extra unique owner index.

`ClassJoinCodeStore` is one thread-safe singleton per API process. It retains one
active record per class, including the issuing Teacher UUID, random code and UTC
expiry. Two dictionaries provide class/code lookups under a shared lock. Expired
entries are reclaimed on access; at most 10,000 unexpired class codes are held.
Capacity exhaustion or five failed collision attempts returns the existing
`503 join_code_unavailable` without evicting another unexpired code or replacing
a still-valid previous code. No user-entered invalid code creates a cache entry.
Keep active codes out of logs.

A new process starts with no codes, while class/student memberships remain in
PostgreSQL. Teacher retrieval generates another ten-minute code after restart;
previous codes cannot be used. Multiple API instances require a separately agreed
shared ephemeral store. Do not deploy this runtime store as independent replicas
and assume codes are shared.

Issuance locks the parent class and Teacher associations and rechecks ownership
before reading/replacing runtime state. Generation uses cryptographic randomness
and omits 0, 1, I and O. Collision/replacement checks are atomic in memory. A failed
or lost issuance response is still uncertain: retrieve the active code before
requesting another regeneration. Runtime state is not enlisted in the PostgreSQL
transaction; there are no code records in PostgreSQL to roll back.

Joining looks up the candidate in memory, locks the parent class, then rechecks
the exact code, expiry and issuing Teacher against current ownership after any
wait. It uses the same class lock order as issuance/deletion. Only the existing
`class_rooms_students` membership is written, using parameterized `ON CONFLICT
DO NOTHING`; the existing UTC-convention `joined_at` behavior is preserved. Class
deletion removes the runtime code after its database transaction commits. Failed
deletions preserve both memberships and the active code. Deleted classes or
changed owners cannot authorize joins using stale runtime entries.

## Verification

Run the isolated PostgreSQL HTTP suite using the instructions in
[Class endpoints](ClassEndpoints.md). It creates a dedicated disposable fixture
with the nine approved application tables and no `class_join_codes` table or
unique single-teacher index. It exercises real HTTP bearer authorization,
MediatR validation, unchanged wire contracts, ten-minute expiry, replacement,
concurrent requests, stale-code/ownership/deletion races, duplicate joins and
injected membership/deletion failures. Runtime-store checks cover collisions,
capacity reclamation, restart behavior and singleton DI. Auth regression uses a
separate disposable database and local SMTP capture.

These checks do not modify the configured local application database or Supabase,
apply any live migrations, or establish physical Android behavior. The historical
December 1 counts described the retired database-backed implementation; use the
December 3 verification results for this version.

December 3 verification: the solution built with zero warnings/errors. The
isolated class suite passed 384 assertions, including 21 runtime-store checks,
61 issuance checks, 147 join/race/rate checks, and 35 deletion/ownership checks.
The separate authentication suite passed 127 assertions; the FE's unchanged
class contract suite passed 22 tests. All database suites used a dedicated
loopback cluster on port 54331, never the configured ColdDb. No Android UI retest
or live migration was performed.
