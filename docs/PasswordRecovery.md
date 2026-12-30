# Password recovery

Implemented November 10, 2026. Recovery is separate from registration email
verification. It does not change account UUIDs, roles, email verification state,
classroom membership, or mobile SQLite data.

## HTTP contract

All three endpoints are anonymous, use the existing `auth` rate limiter, and accept
JSON. The current limit is configured by `Auth:RequestsPerMinute` per client IP.

| Endpoint | Request | Success |
| --- | --- | --- |
| `POST /auth/forgot-password` | `{ "email": "<registered email>" }` | 202 `{ recoveryTicket, email, resendAfter }` |
| `POST /auth/verify-password-reset` | `{ "recoveryTicket": "<challenge UUID>", "code": "<six digits>" }` | 200 `{ resetToken, expiresIn: 600 }` |
| `POST /auth/reset-password` | `{ "resetToken": "<opaque token>", "password": "<new password>", "confirmPassword": "<same password>" }` | 204 |

Calling `forgot-password` again sends a replacement code after the cooldown. The
response email is masked. Unknown emails return 404 `email_not_found`, as explicitly
requested for this application; this discloses whether an email is registered.

Other errors include 400 `invalid_input`, `password_mismatch`, `invalid_reset_code`,
or `reset_expired`; and 429 `resend_wait` or `rate_limited`. A `resend_wait`
response includes the account's current `recoveryTicket`, `email`, and
`resendAfter`. The app must replace any stored ticket with it, because an earlier
response may have been lost after the server issued a new code.

## Email delivery

Updated December 19, 2026. `forgot-password` no longer sends SMTP inside the HTTP
request. After the new challenge commits, the code is put on a bounded in-memory
queue (`EmailDeliveryQueue`, 256 entries) and the endpoint returns 202 with the new
ticket at once. `EmailDeliveryWorker`, a hosted `BackgroundService`, sends each
queued email from its own DI scope with the host's stopping token and a 60-second
limit, never the request's cancellation token.

This fixes a ticket/code mismatch: previously a slow SMTP relay could make the app
time out while the server had already rotated the ticket, so the user received a
code for a ticket the app never saw and every verification failed. A client
timeout or disconnect could also cancel the send after the rotation.

The 503 `email_delivery_failed` recovery response is removed. A delivery failure,
a timeout, or a full queue is logged as a warning (exception type and SMTP status
only, never the recipient or code) and does not fail the request. A 202 therefore
means the code was issued, not that it was delivered. If no email arrives, the user
resends after the 60-second cooldown. Queued emails are lost if the API stops before
sending them. Registration verification email (`VerificationCodes`) is unchanged and
still sends inside its request. Its ticket identifies the account rather than one
code, so a slow send there does not leave the app holding a stale ticket.

## Persistence and concurrency

Apply `TemanBicaraAPI.MobileAPI/Database/002-password-recovery.sql` once before
running the feature. It adds `public.password_reset_challenges` without modifying
existing account records. It is safe to run again. It must not be confused with
the old, empty-database-only `001-auth.sql` migration.

The table enables row-level security and revokes PUBLIC, Supabase `anon`, and
`authenticated` access. It is server-owned state; no public client policy is
created. The API uses its existing privileged direct database connection.

There is one recovery row per account. Six-digit codes expire after 10 minutes,
allow five attempts, and have a 60-second resend cooldown. Codes are stored as
purpose-separated HMAC-SHA256 hashes using the existing verification key. A resend
replaces the challenge UUID and invalidates the previous code and reset grant.

A correct code is consumed and replaced by a random 256-bit reset token. Only the
token's SHA-256 hash is stored. The token expires after 10 minutes and can be
consumed once. Code verification and password replacement both check the password
stamp from the request's original account state.

Each recovery mutation locks the account row inside an explicit PostgreSQL
transaction, so parallel requests cannot lose attempt increments, bypass cooldown,
issue multiple reset grants, or consume the same grant twice. Password replacement,
the `auth_version` increment, and challenge removal commit atomically.

The new mapping is in a DbContext partial extension; scaffold-generated files are
preserved. No automatic startup schema migration or `EnsureCreated` is used against
the Cold DB.

The existing README scaffold command covers the entire public schema. A future
scaffold will therefore include this table. Before regenerating, consolidate its
generated entity, mapping, and DbSet with this extension rather than keeping
duplicate definitions.

## Password and account behavior

New passwords use ASP.NET Core `PasswordHasher`. Validation matches
registration: 8 to 128 characters, not whitespace-only, with matching
confirmation.

Existing bearer credentials fail after a reset because the password stamp changes
and `auth_version` increments. The user signs in again with the new password;
password recovery does not issue an authentication credential. An unverified
account remains unverified and must still finish registration verification.

Previously restored offline local access remains governed by the existing account
lifecycle. A password reset cannot remotely erase offline device data. On
reconnection, the API rejects old credentials and the client blocks online access.

## Verification

The existing `tests/AuthChecks` executable includes PostgreSQL-backed recovery
handlers and HTTP endpoint tests. It uses only the guarded, disposable local
`temanbicara_auth_tests` database. Coverage includes additive/idempotent migration,
unknown emails, normalization, hashed secrets, cooldown, expiry, five attempts,
resend replacement, new service instances, concurrent verification/resend/reset,
SMTP failure continuation, registration isolation, and old-password/credential
rejection after a successful reset. Since December 19, 2026 it also covers: the
endpoint returning before a slow SMTP send finishes, a cancelled request not
aborting the queued send, `resend_wait` returning the current ticket, and
verify, grant expiry, resend, then verification with the new code while the old
code, ticket and grant are rejected. Handler and HTTP tests wait for the queued
email before reading the captured code.

The SMTP boundary uses the existing capture fake; the MailKit implementation is
also exercised against the suite's loopback SMTP server. No recovery email is
sent to a real account by these tests. Real SMTP delivery and native screen
interaction require separate device verification.
