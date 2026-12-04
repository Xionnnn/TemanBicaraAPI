# Teacher class activity reports

Implemented December 1, 2026. The supplied Riwayat Kelas dan Siswa mockup requires
each student's most-used word, total word usage, and a ranked word-frequency table.
The user approved counting card occurrences in `message_completed`, and confirmed
that reports include only students who are still active members of the class.

The user also confirmed the historical boundary: only events since
`class_rooms_students.joined_at` for the current membership are included. Leaving
removes the student from the report; rejoining starts a new report interval and
does not expose the earlier membership's activity.

## Request and response

`GET /classes/{classId}/activity-summary` requires the existing Teacher bearer
credential and ownership of the class. Caller identity comes from authentication,
not request JSON or query parameters. There is no request body or date filter.

Success is `200 OK`, camelCase JSON, with `Cache-Control: no-store`. Illustrative
response:

```json
{
  "classId": 42,
  "className": "Kelas A",
  "metric": "message_completed_card_occurrences",
  "scope": "current_membership",
  "asOf": "2026-12-01T03:00:00+00:00",
  "students": [
    {
      "id": "00000000-0000-4000-8000-000000000001",
      "username": "Siswa",
      "joinedAt": "2026-11-30T00:00:00+00:00",
      "messageCount": 1,
      "totalWords": 3,
      "ignoredMessageCount": 0,
      "words": [
        { "word": "Mau", "frequency": 2 },
        { "word": "Minum", "frequency": 1 }
      ]
    }
  ]
}
```

Only current memberships whose user role is Student are included. A removed
student's entire row disappears. An empty class returns `students: []`; a student
without usable activity remains in the roster with zero counts and an empty word
list. The first frequency entry supplies the first chart; `totalWords` supplies
the second. The same list supplies the per-student table, avoiding contradictory
duplicate statistics in the response.

Students follow username/UUID ordering. Words sort by descending frequency, then
ordinal label text for deterministic ties. Historical labels remain exact,
including casing; identical label text across assets is combined. A label such as
Saya Mau is one card occurrence, not two space-delimited tokens. Repeated cards in
the same recorded sentence each count. Counts are not rounded or estimated.

`messageCount` counts usable recorded playback-request events, not proof that audio
finished or was heard. Playback repetition rules govern event creation; this read
endpoint does not recreate those events or deduplicate distinct server event IDs.
Synchronization must eventually enforce stable-ID ingestion deduplication.

`asOf` is the server's UTC report cutoff, not a synchronization watermark. Future
occurrence timestamps are excluded. Sessions may be open; event occurrence time,
not session start/end or upload receipt time, determines eligibility.

## Recognized completed-sentence payload

The read contract now recognizes this versioned shape in `event_logs.payload`:

```json
{
  "version": 1,
  "items": [
    { "assetId": "local-asset-reference", "label": "Mau" },
    { "assetId": "local-asset-reference", "label": "Mau" },
    { "assetId": "another-asset-reference", "label": "Minum" }
  ]
}
```

`items` is a nonempty ordered array. Every item has nonblank string `assetId` and
`label` properties; the report treats the asset reference as opaque snapshot data
and does not join it to the current assets table. Renaming/removing an asset does
not rewrite labels or lose its historical word usage. Unknown additional fields
are tolerated; duplicate property names, unsupported versions, incomplete items,
and null/invalid payloads make the whole event unusable. Partial items are never
counted. Each unusable eligible `message_completed` increments that student's
`ignoredMessageCount`, so the frontend can identify an incomplete report instead
of silently claiming complete zero activity. `asset_selected` is excluded entirely.

This is a reporting payload contract, not an implemented writer or synchronization
ingestion route. It does not settle local/server entity-ID mapping, uploads,
durable bookkeeping, conflict handling, or the other pending sync decisions.

## Access and storage behavior

The handler uses a read transaction and shared locks on the class, teacher
association, and current memberships. Ownership is checked under the lock.
Membership removal or ownership transfer already in progress is resolved before
the report can return student data. Streaming eligible event payloads avoids
loading the full event history into an array; aggregation retains word counts.
The operation writes no classes, memberships, accounts, assets, sessions, or events.

Missing/inaccessible classes return `404 class_not_found`; legacy multiple-teacher
classes return `409 class_teacher_conflict`. Invalid IDs return `400`; absent or
invalid credentials return `401`, wrong roles `403`, and unexpected storage errors
`503`. Cancellation propagates to queries and releases the read transaction.

Events belong to a student through `sessions.usersid`. They contain no class ID.
This report groups current class members' account activity; it cannot prove where
an activity occurred. The same eligible event can appear in more than one current
class's report. No class-attribution data has been invented.

The endpoint uses existing Cold tables and needs no new schema migration. It does
not read a device's SQLite database directly. Device activity is now uploaded by
`POST /sync/batches`; see [Synchronization](Synchronization.md). Reports include
accepted uploads according to the existing active-membership and joined-at scope.
Offline activity remains absent until a later relevant action successfully syncs.

## Verification

The dedicated PostgreSQL class suite covers counting/repeats, multiword labels,
historical label preservation, rank ties, invalid payload quality counts, time
boundaries, zero/empty states, membership removal/rejoin, concurrent ownership
changes, cancellation, no writes, and auth/OpenAPI contracts. Existing auth tests
run separately. The sibling frontend validates nested totals/rankings and uses the
real report through the existing account-scoped transport. Its Android verification
and remaining device checks are documented in its repository.
