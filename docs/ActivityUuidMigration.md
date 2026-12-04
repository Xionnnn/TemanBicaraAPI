# UUID identities for activity and assets

Requested December 4, 2026. The BE model now uses `Guid` for `Asset.Id`,
`Session.Id`, `EventLog.Id`, and `EventLog.Sessionsid`. Their PostgreSQL type is
`uuid`. IDs for classes and roles remain `bigint`; user UUIDs remain unchanged.
The UUID defaults are configured through the EF partial model and accept a
caller-supplied UUID without replacing it.

## Applying the script manually

Use [005-activity-asset-uuids.sql](../TemanBicaraAPI.MobileAPI/Database/005-activity-asset-uuids.sql)
on the intended Cold database before starting this BE version. The application
does not execute it automatically. No configured local database or Supabase
database was migrated while preparing this change.

If restoring an older SQL snapshot, restore it first, then apply `005`; the old
snapshot was not rewritten as part of this change.

Stop the API, keep a backup, select the correct database in Query Tool, and run
the whole file. The script is plain PostgreSQL SQL with one transaction. It
does not create/switch databases, add extensions, create permanent tables or
reset existing rows. It takes exclusive locks on the three affected tables,
with a five-second lock timeout. Use an account allowed to alter these tables
and access all their rows; RLS filtering is not silently accepted.

For legacy `bigint` columns, it generates one UUID per asset/session/event and
converts `event_logs.sessionsid` using the same session mapping. Existing primary
keys/indexes are rebuilt by the type change. The original event-to-session foreign
key definition, including actions and deferral/validation state, is restored.
Integer ID generators for the converted columns are retired and replaced by
`gen_random_uuid()` defaults. Unrelated sequences, columns, account ownership and
timestamps are preserved.

The result grid contains `entity`, `legacy_id`, and `uuid_id`. Export it if legacy
ID reconciliation is needed, and use it only after the transaction commits.
The mapping and helper functions are temporary and removed after success.
Running the script again when all four columns are already UUID does not
regenerate identities or modify rows. A partially converted/mixed schema is
rejected for explicit review.

Additional incoming foreign keys, custom triggers, views or incompatible custom
constraints require review before conversion. The script rejects extra incoming
FKs/custom triggers and PostgreSQL rejects incompatible dependencies; failures
roll back the transaction. In a Query Tool session left in an aborted transaction,
run `ROLLBACK;` before investigating/retrying. A rollback does not recover the old
IDs after a successful commit; keep the backup and mapping for that purpose.

## Historical payloads

For version-1 `asset_selected.assetId` and
`message_completed.items[*].assetId`, existing numeric asset IDs are replaced
with their mapped UUID strings. Repeated items retain their order and identity;
labels, picture snapshots and other JSON fields are retained. Rewritten JSON may
be reformatted. Unknown payload versions, NULL payloads and already-UUID/opaque
identifiers are not rewritten. An ID whose asset was previously deleted remains
historical data; no replacement asset is fabricated.

Legacy Cold records receive new UUIDs because their integer IDs cannot recover
an existing device's SQLite UUIDs. The migration does not automatically reconcile
those datasets. Once the actual database is migrated, new synchronized records
can retain the UUID generated on the device instead of requiring an integer
mapping. Ownership checks, transactional batch ingestion and UUID-based
session/event deduplication are now implemented by `POST /sync/batches`; see
[Synchronization](Synchronization.md). That endpoint adds no Cold table or schema
migration. It does not automatically reconcile legacy device identities.

## Verification

The guarded fixture refuses external hosts and database names other than the
dedicated `temanbicara_uuid_migration_tests`. It resets only synthetic data in
that fixture, never the configured `ColdDb`:

```powershell
$env:TEMANBICARA_UUID_TEST_DB = 'Host=127.0.0.1;Port=YOUR_TEST_PORT;Database=temanbicara_uuid_migration_tests;Username=postgres'
dotnet run --project tests/UuidMigrationChecks/UuidMigrationChecks.csproj --no-launch-profile
```

Checks cover populated/empty legacy tables, both identity and serial IDs, the
event/session FK, large integer asset references, versioned payloads, historical
metadata, client/server UUIDs, constraint enforcement, reruns, temporary cleanup,
late-error rollback and rejection of unsupported dependencies/mixed schemas.
The existing class/report and authentication suites additionally exercise the
new UUID EF model against separate disposable databases.

December 4 results on PostgreSQL 18.1: 44 migration assertions, 384 class/runtime/API
assertions and 127 authentication assertions passed in separate databases on an
isolated temporary cluster. The solution built with zero warnings/errors. These
results do not mean that the configured application database has been migrated.
