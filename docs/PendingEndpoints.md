# Pending endpoint contracts

Prepared November 30, 2026. These five routes are scaffolds for contract discussion.
Controllers, MediatR requests/handlers, access checks, and applicable route-ID
validators are connected. Authorized requests return `501 Not Implemented` with
`ApiError.code = "contract_pending"`. No business operation runs and no payload
is stored. The five working class endpoints remain separate; see
[Class endpoints](ClassEndpoints.md).

## Prepared routes

| Route | Access before returning 501 | Handler |
| --- | --- | --- |
| `DELETE /classes/{classId}` | Teacher linked to this class | `DeleteClassHandler` |
| `POST /classes/{classId}/join-code` | Teacher linked to this class | `CreateClassJoinCodeHandler` |
| `POST /me/classes/join` | Student | `JoinClassHandler` |
| `GET /classes/{classId}/activity-summary` | Teacher linked to this class | `GetClassActivitySummaryHandler` |
| `POST /sync/batches` | Authenticated Teacher or Student | `SubmitSyncBatchHandler` |

The existing bearer authentication resolves identity from server-validated claims.
User IDs inside request JSON cannot select the caller. Teacher class checks perform
read-only queries against existing memberships. They return `404 class_not_found`
for inaccessible or missing classes. A nonpositive class ID returns `400`; missing
credentials return `401`, and an incorrect role returns `403`.

Sync access at this stage only permits known authenticated roles to reach the
placeholder. Which roles may upload each record type, record ownership validation,
and acceptance rules still need a contract. A `501` response accepts no records
and acknowledges no persistence.

## Provisional bodies and response

Join and sync bind an optional `JsonElement?` payload. Empty bodies and syntactically
valid JSON reach the scaffold; malformed JSON returns `400`. There is no approved
field schema, required code field, batch structure, or content validation yet.
Allowing JSON parsing does not mean that any submitted record is valid or accepted.
The other three routes have no body model. Report filters and success DTOs have
not been defined.

All five scaffolds use the existing `ApiError` envelope. Its principal fields for
an authorized class-deletion request are:

```json
{
  "code": "contract_pending",
  "message": "Kontrak penghapusan kelas belum ditetapkan. Operasi belum dijalankan."
}
```

The operation name in `message` varies by route. OpenAPI explicitly documents
`501` for these actions and advertises no successful `2xx` response. Availability
of a route in OpenAPI does not establish feature readiness.

## Decisions to resolve

| Area | Unresolved decisions |
| --- | --- |
| Class deletion | Delete the shared class or unlink one teacher; who may delete; effects on memberships and historical access. |
| Join codes | Storage/schema, generation, expiry, renewal/revocation, reuse, and permission to issue a code. |
| Join class | Request fields, code validation, duplicate membership, expiry/renewal races, and error responses. |
| Reports | Count `asset_selected` or words in `message_completed`; date scope, membership-history access, filters, and response shape. |
| Sync | Local/server ID mapping, batch schema/limits, dependencies, ownership, duplicate/conflict rules, partial acceptance, acknowledgments, and retries. |

Academic year remains a separate class-schema decision. This preparation adds no
tables, migrations, TTL, reporting metric, upload acknowledgment, or retry policy.
Confirmed offline/event rules in the frontend documents still apply.

## Next implementation step

After agreement for an operation, replace its provisional request/response types,
implement the handler and semantic validation, and add any required data-preserving
migration. Replace the controller's explicit `501` with the agreed success/error
contract and update OpenAPI and tests. Connect the frontend only when the operation
is implemented; the current UI continues to show these features as unavailable.

## Verification

Run the existing isolated class suite as described in [Class endpoints](ClassEndpoints.md).
It now includes all five scaffolds. On November 30, 127 assertions passed: the
original 70 working-class assertions, 47 scaffold assertions, and 10 OpenAPI checks.
Checks cover authentication/role/class access, positive route IDs, optional bodies,
malformed JSON, explicit pending responses, and unchanged stored class, membership,
account, asset, session, and event data. The existing authentication suite passed
122 regression assertions in a separate local test database.

These are local HTTP/PostgreSQL checks. They do not verify a hosted deployment or
future business behavior; the unresolved operations remain unimplemented.
