# Endpoint implementation status

Updated December 4, 2026. The previously prepared endpoints are now implemented:
class deletion, join-code issuance/replacement, joining, activity reporting and
`POST /sync/batches`. None of these routes returns `501 contract_pending`.

See [Class endpoints](ClassEndpoints.md), [Class join codes](ClassJoinCodes.md),
[Activity reports](ActivityReports.md), and [Synchronization](Synchronization.md)
for their current contracts and limits. Sync uses existing UUID Cold tables and
an empty 204 after transactional commit. It adds no technical receipt table.

Remaining limits include legacy Cold/device UUID reconciliation, asset requests
arriving out of order from multiple devices without tombstones, real Android
successful-sync verification, and hosted environment verification. Custom image
bytes, dictionaries and cross-device restoration are excluded from this scope.

The guarded class/sync suite passed 524 assertions on disposable PostgreSQL,
including 152 sync assertions and the real FE SQLite/HTTP bridge. The separate auth
suite passed 127 assertions. These results do not certify a production deployment.
