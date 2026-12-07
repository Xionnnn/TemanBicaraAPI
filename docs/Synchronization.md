# Hot-to-Cold synchronization

Implemented December 4, 2026. `POST /sync/batches` accepts authenticated device
batches and commits sessions, activity events and custom asset metadata to the
existing Cold tables. The requested UUID migration `005` must already be applied.
This implementation adds no table, column, index or automatic schema migration.
It does not upload dictionaries, custom image bytes or local file paths, and does
not download/restore Cold data to a device.

## Contract

Send a bearer credential and `application/json`:

```json
{
  "version": 1,
  "batchId": "7c5b9891-3d37-4016-9e13-12a5c2308992",
  "operations": [{
    "operationId": "6f3681d4fbf94c85bfc72b38d93d6773",
    "entity": "session",
    "action": "upsert",
    "recordId": "c055104f-a349-4d5a-8532-d67db05a47ca",
    "data": {
      "startedAt": "2026-12-04T01:00:00.000Z",
      "endedAt": null,
      "createdAt": "2026-12-04T01:00:00.000Z",
      "updatedAt": "2026-12-04T01:00:00.000Z"
    }
  }]
}
```

At most 100 operations and 512 KiB of UTF-8 request bytes are accepted. Empty
`operations` is a successful no-op. IDs are nonempty UUIDs; `operationId` is a
unique 32-character lowercase hexadecimal queue ID within a batch. Timestamp
strings must specify UTC (`Z` or `+00:00`); Cold timestamps remain UTC-valued
`timestamp without time zone`. Unknown, duplicate and missing fields are rejected.

| Entity/action | Exact data fields |
| --- | --- |
| `session/upsert` | `startedAt`, nullable `endedAt`, `createdAt`, `updatedAt` |
| `event/upsert` | `sessionId`, `eventType`, `payload`, `createdAt`, `updatedAt` |
| `asset/upsert` or `asset/delete` | `assetName`, `defaultName`, `sourceType: "custom"`, `createdAt`, `updatedAt` |

Asset deletes carry the retained queue metadata, even after local removal.
Events accept only the agreed version-1 snapshots:

- `asset_selected`: `{ "version": 1, "assetId": "<UUID>", "label": "<historical label>" }`.
- `message_completed`: `{ "version": 1, "items": [{ "assetId": "<UUID>", "label": "<historical label>" }] }` with a nonempty ordered array.

Labels retain case, whitespace and repeated card occurrences. Nonblank strings
are required for names/labels; `defaultName` may be empty. NUL characters are
rejected. The FE removes image snapshots and paths before transport.

## Ownership and transactions

Identity comes exclusively from the authenticated bearer. Students may upload
their sessions, events and custom assets. Teachers may upload their custom asset
metadata, but cannot create student activity through preview. Existing records
must belong to the caller. Global builtin assets cannot be edited or deleted.
An event must reference an owned session already stored or earlier in its batch.
A known custom asset belonging to someone else cannot be used in a new snapshot.
Missing/deleted asset rows do not prevent historical snapshots from uploading.

One transaction covers the entire batch. A transaction-scoped advisory lock
serializes an account's batches. Sorted record locks protect concurrent UUID
claims across accounts. Queries and writes receive request cancellation. Only
after commit does the API return an **empty HTTP 204**; any failure accepts no
partial batch. FE acknowledgment deletes only sent queue operation IDs, preserving
changes queued while the request was in flight.

| Status | Meaning |
| --- | --- |
| `204` | Entire batch committed, including idempotent no-ops |
| `400 invalid_input` | Invalid envelope, operation or snapshot |
| `401` / `403 forbidden` | Invalid credential, role or record access |
| `409 sync_dependency_missing` | Parent session absent/not yet processed |
| `409 sync_conflict` | Existing UUID has incompatible immutable identity/content, or a database key conflict |
| `413` | Request exceeds 512 KiB |
| `503 service_unavailable` | Storage/service failure; retry on a later relevant action |

## Retry and Hot DB authority

Record UUIDs deduplicate session/event inserts without a technical receipt table.
Session creation/start times are immutable; updates preserve a closed session and
monotonic stored update/end times. Event origin, session, type and historical
payload are immutable. Replays retain the first server `received_at`; updates may
advance `updated_at`. Cold `received_at` is the server receipt clock. Empty 204
does not return receipt times, so Hot `received_at` is not fabricated or updated.

Custom asset upserts/deletes follow ordered Hot operations. The FE joins pending
asset IDs to current Hot rows before every attempt: present means latest metadata
upsert; absent means delete using retained queue metadata. Thus an unsent historical
upsert is not replayed after local deletion, including deletes beyond the first
100 queue rows. An edit/delete during an upload queues a later operation. Asset
metadata updates are not discarded solely because a device clock moved backwards.
Deletion preserves historical event labels and does not delete sessions/events.
Empty batches or a fresh empty device never sweep existing server assets.

As explicitly requested, neither `sync_operations` nor persistent tombstones are
added. `batchId`/`operationId` are transport identifiers, not durable server receipts.
The API cannot recognize a deliberately replayed obsolete asset upsert after its
row was deleted, nor retain ownership for a deleted UUID. The normal FE avoids
such replays by reprojecting Hot state and using its single ordered uploader.
There is no guaranteed conflict resolution for requests arriving out of order
from multiple devices, or an old request that reaches the server after a newer
request committed. Client cancellation does not undo an already committed server
transaction. A later relevant action resends pending state; it is not periodic
background synchronization. Cross-device restoration/merging remains out of scope.

## Verification

Run the guarded disposable PostgreSQL class suite from the BE root. It refuses
non-loopback hosts and database names other than `temanbicara_class_tests`, and
**deletes/recreates that fixture database**. Never point it at application data.

```powershell
$env:TEMANBICARA_CLASS_TEST_DB = "Host=127.0.0.1;Port=<fixture-port>;Database=temanbicara_class_tests;Username=postgres"
$env:TEMANBICARA_FE_ROOT = "E:/BINUS/Skripsi/Teman Bicara/TemanBicaraFE"
dotnet run --project tests/ClassChecks/ClassChecks.csproj --no-launch-profile
```

The optional FE root enables `scripts/sync-integration.cjs` through fixture-only
Student/Teacher/second-account credentials passed in the child process environment.
The guarded backend fixture creates and joins a class through actual HTTP APIs.
The child uses production ActivityRecorder, account-specific SQLite files, schema
triggers, outbox, shared queue, coordinator, transport and report decoder. It records
Saya/mau/minum, clears, then records Saya/minum; the report must contain two
sentences, five card occurrences and frequencies Saya=2, mau=1, minum=2.

The expanded flow checks offline/reopen, unchanged output, duplicate deliveries,
late acknowledgment after switching accounts, historical rename/delete, Teacher
preview, and membership removal/rejoining. The teacher report's word counts remain
consistent throughout. It also server-renders the actual TeacherHistoryView with
native primitive/query/layout adapters at phone/tablet/large-text inputs; this
checks chart/table values and captions rather than native visual layout or gestures.

December 4 expanded results: 538 class/sync/OpenAPI assertions passed, including
166 sync assertions and the recorder-to-report/component bridge; all 127 FE desktop
tests and TypeScript/Expo lint passed. The prior ingestion-only run passed 524 assertions
and 127 separate auth regressions. No production behavior or schema changes were
needed for the known-activity scenario. Coverage also retains ownership/collisions,
builtin protection, rollback, cancellation, request limits and nine-table schema
checks. Only disposable loopback PostgreSQL and task-owned SQLite files were used.
Successful ingestion has not been newly verified in the Android app, on physical
devices, or against a hosted API/real application database. Earlier Android evidence
covered the old 501 path. The frontend's [verification report](../../TemanBicaraFE/docs/SyncFrontendVerification.md)
records exact results and remaining checks.
