# Pending endpoint contracts

Updated December 1, 2026: only batch synchronization remains a scaffold.
Controllers, MediatR requests/handlers, access checks, and applicable route-ID
validators are connected. Authorized requests return `501 Not Implemented` with
`ApiError.code = "contract_pending"`. No business operation runs and no payload
is stored. Class deletion, join-code issuance, student joining, and the activity
report are implemented; see [Class endpoints](ClassEndpoints.md),
[Class join codes](ClassJoinCodes.md), and [Activity reports](ActivityReports.md).

## Prepared routes

| Route | Access before returning 501 | Handler |
| --- | --- | --- |
| `POST /sync/batches` | Authenticated Teacher or Student | `SubmitSyncBatchHandler` |

The existing bearer authentication resolves identity from server-validated claims.
User IDs inside request JSON cannot select the caller. Missing credentials return
`401`; unsupported account roles return `403`. Implemented class operations enforce
their separate class ownership and membership rules.

Sync access at this stage only permits known authenticated roles to reach the
placeholder. Which roles may upload each record type, record ownership validation,
and acceptance rules still need a contract. A `501` response accepts no records
and acknowledges no persistence.

## Provisional bodies and response

Sync binds an optional `JsonElement?` payload. Empty bodies and syntactically
valid JSON reach the scaffold; malformed JSON returns `400`. There is no approved
batch structure or content validation yet.
Allowing JSON parsing does not mean that any submitted record is valid or accepted.
The report now has a concrete success DTO and is no longer a scaffold.

The scaffold uses the existing `ApiError` envelope. Its principal fields for
an authorized sync request are:

```json
{
  "code": "contract_pending",
  "message": "Kontrak sinkronisasi batch belum ditetapkan. Operasi belum dijalankan."
}
```

OpenAPI explicitly documents `501` for sync and advertises no successful `2xx` response. Availability
of a route in OpenAPI does not establish feature readiness.

## Decisions to resolve

| Area | Unresolved decisions |
| --- | --- |
| Sync | Local/server ID mapping, batch schema/limits, dependencies, ownership, duplicate/conflict rules, partial acceptance, acknowledgments, and retries. |

Academic year remains a separate class-schema decision. This preparation adds no
upload acknowledgment or retry policy for synchronization.
Migrations `003` and `004` belong to implemented class deletion and class codes.
Confirmed offline/event rules in the frontend documents still apply.

## Next implementation step

After agreement for an operation, replace its provisional request/response types,
implement the handler and semantic validation, and add any required data-preserving
migration. Replace the controller's explicit `501` with the agreed success/error
contract and update OpenAPI and tests. Connect the frontend only when the operation
is implemented; the current UI continues to show these features as unavailable.

## Verification

Run the existing isolated class suite as described in [Class endpoints](ClassEndpoints.md).
It now checks only sync as pending, plus implemented class deletion, code issuance,
joining, and activity reporting. Earlier counts below describe earlier snapshots.
On November 30, 127 assertions passed for the original five scaffolds: the
original 70 working-class assertions, 47 scaffold assertions, and 10 OpenAPI checks.
Checks cover authentication/role/class access, positive route IDs, optional bodies,
malformed JSON, explicit pending responses, and unchanged stored class, membership,
account, asset, session, and event data. The existing authentication suite passed
122 regression assertions in a separate local test database.

On December 1, 154 class/scaffold/OpenAPI assertions passed after implementing
deletion and the single-teacher constraint. The four remaining scaffolds still
return `501` without changing stored records.

After class-code implementation, snapshot checks also include persisted join
codes when verifying that the remaining `501` responses do not change data.
The updated suite passed 348 assertions, with 122 separate authentication checks.

These are local HTTP/PostgreSQL checks. They do not verify a hosted deployment or
future business behavior; the unresolved operations remain unimplemented.

After activity reporting was implemented, 370 class/scaffold/OpenAPI checks and
122 auth regressions passed. Sync is now the only route asserted to return 501.
