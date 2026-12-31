# Operator guide

This guide explains how the current Blazor operator UI works, what information each page shows, and how the existing workflows behave.

## Operator UI summary

The current UI is a Blazor Server app with a sign-in-first browser flow and these protected operator pages:

- `/`
- `/status`
- `/ig-login/history`
- `/configuration`
- `/administration/authentication`

When launched from the Aspire dashboard, the Operator UI link opens the home route (`/`).

The signed-in operator experience now uses a shared shell with:

- a compact top header with the site title on the left
- the current operator identity, sign-in or sign-out action, and theme toggle on the right
- a centered environment badge when runtime environment information is available
- a left navigation area that preserves route order and can be collapsed on desktop and laptop widths

The left navigation still changes based on the signed-in operator role.

## Navigation

| Route | Purpose |
| --- | --- |
| `/` | UI entry route. It redirects anonymous users to sign-in on first access and shows the signed-in home overview for authenticated operators. |
| `/status` | Runtime status, trading-schedule state, auth state, current IG login state, latest successful non-secret payload details, and recent auth events. |
| `/ig-login/history` | Retained daily first-successful non-secret IG login payloads within the 90-day retention window. Distinct from the current-state latest payload on `/status`. |
| `/market-categories` | Browse the saved category catalogue, review shared interest and collector status, and manage interest as an Operator. |
| `/market-categories/{CategoryCode}/instruments` | Viewer-protected, paged browsing of the saved instrument snapshot for the exact category code, with saved collection status and Operator/Administrator preview and retry. |
| `/configuration` | Operator-managed configuration, notification settings, trading-schedule values, and write-only IG credential updates. |
| `/administration/broker-environments` | Administrator-only broker catalog. Shows each environment's lifecycle and availability, supports credential replacement, and provides recovery guidance when the required catalog is empty. |
| `/administration/authentication` | Administrator-only summary of the configured auth provider, role claim type, and protected API audience. |
| `/account-preferences` | Operator-only live Test-account trailing-stops control and read-only verified observations. The feature does not authorize real orders or monetary exposure. |
| `/authentication/sign-in` | Starts sign-in. In automated local tests this also lists the seeded local test users. |
| `/authentication/sign-out` | Requires an authenticated browser session, accepts an antiforgery-protected POST from the shared header, and ends the platform session before returning to the UI entry route, which prompts for sign-in again. |
| `/authentication/access-denied` | Dedicated denied-access page for signed-in users who lack the required platform role. |

## Market categories and saved instruments

`/market-categories` reads the current applied environment's saved SQL
catalogue. It does not call IG or offer a manual category refresh; the
schedule-gated worker refreshes categories automatically. The instrument
collection status appears above saved categories. Category codes are links to
their saved instruments without an additional suffix or underline. Viewers
see category interest as a disabled checkbox; Operators can select or clear an
accessible, visually unlabelled checkbox for each current
category. Interest is shared across operators in the applied broker
environment, starts unchecked for a new category, and is saved with a shared
revision. A revision conflict keeps the saved selection visible and asks the
Operator to reload before another edit. Selecting a category also queues a
one-off collection request for it (unless one is already active); the API
does not call IG while saving, and the background collector processes the
request inside the trading window and allowance. Clearing interest stops
future scheduled collection but does not cancel a request already queued.
Each category row shows its saved request status, such as queued, waiting, or
failed; the list does not poll per-category requests in the background.

### First catalogue download

When no catalogue has been saved for the applied environment, opening the
interactive Market Categories page as an Operator or Administrator requests
the first download. The page does not request work if IG credentials or a
positive daily request allowance are missing. It shows **Setup required**
instead; finish configuration and reopen the page. A Viewer waits for an
operator unless a saved request already exists, in which case the Viewer can
follow its progress without starting or retrying work.

- **Downloading** means the request is queued or running.
- **Waiting for the trading window** shows the next opening when one is
  known. **Waiting for the shared daily request allowance** means setup is
  present but the collector cannot use enough allowance now. The request
  can resume in an eligible trading window when allowance is available.
- If the configured daily allowance is **too small for the download**, an
  Operator or Administrator should review and increase the approved
  allowance in Configuration. A daily reset alone will not help. The saved
  request waits for setup without offering a retry, and Viewers see only
  that an operator needs to complete setup.
- **Retry download** is shown only to a user with the Operator role, for a
  safe eligible failure with setup ready. Administrator alone is not enough.
  Reopening the page does not retry a failure. If the displayed failure is
  no longer current, the page reads the latest saved state instead.

The page checks saved progress until it reaches a result, the applied
environment changes, or you leave. Leaving does not cancel saved work.
A saved catalogue, even an empty one, is shown in the normal table and never
triggers first-load work. When the first saved catalogue arrives, the table
appears without waiting for the schedule and quota to refresh.
See [the first-load API](api-reference.md#first-catalogue-download).

### Saved catalogue and instrument browsing

The Instrument collection and Saved categories panels can each be collapsed
or expanded; both start open. Instrument collection places the schedule
beside the daily request quota when space permits. If no allowance is
configured, it explains that collection is paused. The panel does not display
the internal collector state or scheduling reason.

Interested categories that have been removed from the current catalogue are
shown as dormant. They are not collected while absent and can become eligible
again if IG lists the category later. `Non-tradeable` is provider metadata,
not a decision about trading permissions.

Select a category code to open `/market-categories/{CategoryCode}/instruments`.
The page reads instruments only from the saved, versioned SQL snapshot, and is protected for
Viewers as well as Operators. It distinguishes not-yet-collected from a
successfully completed empty snapshot. Collection and retrieval times use the
same local short date/time format as the scheduled check and account details;
the saved UTC instant remains available in the time element. Each saved
instrument on the current page has a named tab
with its market data and provider details below; the tab strip scrolls
horizontally when names exceed the available width. Next and Previous load
further pages by opaque cursor, without fetching the full category. Pagination
shows the exact page count when the current page is the last page; while a
next-page cursor exists, it shows a lower bound (for example,
`Page 1 of at least 2`) because the API does not provide a total page count. If a
worker publishes a newer snapshot while browsing, the stale-cursor warning
retains the visible page and offers a reload from the first page.

When an Operator or Administrator opens a category that has no saved snapshot
and no known request, the page sends one preview request for it. The preview
is a one-off collection: it spends the shared daily request allowance like
any other collection, does not select the category's interest, and does not
add the category to scheduled refreshes. Viewers, already collected or
complete-empty categories, and categories with an existing request only read
saved data; the page never sends a preview while prerendering or polling.

While a request is queued or running, the page shows an indeterminate
progress indicator with status text. A waiting or failed request is explained
in an alert, with the next eligible time when one applies:

- **Waiting for the trading window** means collection resumes after the next
  window opening.
- **Waiting for the daily allowance** means today's remaining allowance is
  too small; it resumes on the next trading day. If the allowance is unset or
  zero, the alert asks you to check the allowance in Configuration.
- **Failed** shows a safe reason, for example that the category needs more
  than the configured daily allowance or could not finish within a full
  trading window.

The page polls saved data at a bounded interval (a few seconds while queued
or running, at least 15 seconds and at most 60 seconds while waiting), stops
on completion, failure, navigation, or an environment change, and loads the
saved SQL result after success. A failure keeps the last usable snapshot
visible and is not retried automatically. Operators and Administrators see
**Retry** only for an eligible failed request; retry queues a new attempt and
spends allowance when it runs. A failure caused by an allowance smaller than
the category needs becomes retryable only after the configured allowance is
large enough. If the applied environment changes, preview, retry, and
interest writes are rejected and the page asks you to reload.

Bid and offer values are saved provider snapshot values, not live prices,
streaming quotes, or trading instructions. The provider's `updateTime` is
shown as IG-supplied text. Collector status reports schedule, next wake-up,
request budget, collection outcome, and safe failure state; it does not expose
credentials or raw provider diagnostics. Failure to load status is shown
separately and does not blank successfully loaded category or instrument data.

## Broker environment catalog

Administrators use `/administration/broker-environments` to inspect the broker
catalog. The `IG Demo` entry normally has lifecycle `Active` and availability
`Available`. These are separate values: lifecycle indicates that the catalog
entry is in service, while availability indicates whether it can currently be
used. The credential indicator changes to `Present` only when the complete
persisted credential set can be read successfully; replacing credentials does
not change the lifecycle or availability values.

If the Catalog panel reports that it is empty, do not create a replacement
environment. Restart the Desktop or Development platform first. Startup checks
and restores the mandatory `IG Demo` catalog entry and its associated profiles
without replacing existing credentials or operator-managed profile values. If
the catalog remains empty after restart, review the API startup logs and verify
that the API uses the intended SQL Server database.

## Sign-in and sign-out

When the app is first opened in a fresh browser session, the UI entry route immediately sends the browser to sign-in before any operator content is shown.

The signed-out header action uses the same shared sign-in entry behavior and explicitly requests `prompt=login`, so starting sign-in from the header also requires an interactive authentication step instead of silently reusing an existing identity-provider session.

If the browser still has an authenticated platform cookie but no longer has a usable delegated access token, the UI treats that session as stale, clears the platform cookie, and sends the browser back through sign-in instead of rendering a broken signed-in shell.

- in lightweight local test runs, `/authentication/sign-in` lists the seeded local users used by automated tests
- in container-assisted local runs, sign-in redirects the browser to Keycloak
- sign-out requires an authenticated browser session, submits an antiforgery-protected POST from the shared header, clears the platform cookie, and, for OpenID Connect providers, ends the identity-provider session before returning the operator to `/`

If a pre-provisioned user authenticates without a platform role, the UI routes the user to `/authentication/access-denied`.

Signed-in operators can switch between the dark and light themes from the shared header. The UI defaults to the dark theme when no browser preference has been stored yet, and the selected theme is restored in the same browser on later visits.

## Home overview

The home page now acts as a lightweight operator overview after sign-in.

### Signed-out presentation

When the operator is signed out, `/` does not render a public landing surface. Instead, it redirects straight to the sign-in flow. The shared signed-in navigation shell is not shown before sign-in.

### Signed-in overview content

When the operator is signed in with a platform role, the home page shows:

- an operational summary card with platform environment, broker environment, session status, and schedule state
- a compact active-alert and notable-event summary list
- a recent activity list based on the latest auth event history

The overview remains summary-first. It does not introduce home-page quick actions.

## Status page

The status page is the main runtime dashboard.

It now uses grouped accordion sections so operators can focus on higher-priority information first while still keeping multiple sections open at the same time.

### Environment panel

The environment panel shows:

- platform environment
- broker environment
- live option availability

This makes the currently active context easy to verify before any operator action.

### Trading schedule panel

The trading schedule panel shows:

- whether the schedule is active
- the current schedule reason
- daily start and end time
- configured trading days
- weekend behavior
- configured bank holidays
- configured time zone

This explains whether the platform considers itself in schedule or out of schedule.

### Auth state panel

The auth state panel shows:

- session status
- whether the platform is degraded
- blocked reason
- retry phase
- automatic attempt number
- next retry time

When the platform is degraded, the page also shows a warning banner.

### IG login panel

The IG login panel keeps the current broker-login view separate from the generic auth supervision summary.

It shows:

- the current IG login state label used by the UI (`Active`, `Retrying`, `Failed`, `Blocked`, `Not signed in`, or `Out of schedule`)
- schedule context and the current schedule reason
- retry context for the current login state
- last login attempt time
- last successful login time
- latest failure summary when one exists

The latest failure summary is classified into clear operator-facing messages such as invalid credentials, forbidden access, request timeout, rate limiting, broker unreachability, or an unexpected broker response. These messages remain secret-safe and never include the configured API key, identifier, password, `CST`, or `X-SECURITY-TOKEN` values.

When the state is `OutOfSchedule`, the blocked reason shown in the status and IG login panels is the current governing inactive reason. A normal rollover from one inactive reason to another is non-fatal: the platform refreshes the persisted reason and validation timestamp without creating a retry, notification, or failure summary. Continued inactivity with the same reason follows the same no-side-effect path.

When a successful IG login payload has been captured, the same panel also exposes an expandable **Latest successful IG login payload details** area.

The expandable details show:

- capture time and trading day
- current account identifier
- Lightstreamer endpoint when supplied
- session expiry when supplied
- stored non-secret response headers
- the raw non-secret payload JSON captured from the latest successful login

Session tokens returned by IG are intentionally excluded from the details area. The expandable payload shows only the approved non-secret snapshot fields persisted by the backend.

The details area is intentionally current-state-focused. It shows the latest successful payload only and does not replace the future retained-history experience.

### IG Demo proof data panel

The status page also includes an accordion section titled **IG Demo proof data**.

It appears alongside the IG login panel as a standard grouped status section. Operators can leave it collapsed when they only need a quick login summary or expand it when they want to review the latest read-only proof snapshot.

When no proof data has been captured yet, the expanded panel shows the empty-state message: **No IG Demo proof data has been retrieved yet**.

When proof data is available, the panel shows:

- **Preferred account** — the display name of the account marked as preferred in the IG Demo account list, or the first account when no preference is set
- **Account ID** — the IG account identifier for the preferred account
- **Balance** — the preferred account balance in the account's base currency, formatted to two decimal places
- **Open positions** — the number of currently open positions in the Demo account
- **Retrieved at** — the local time when the proof data was last successfully captured

The hint text shown in the panel is: **Data sourced from IG Demo (read-only). No trades or orders have been placed.**

The proof-data view is refreshed after each successful Demo auth tick. It is not continuously polled.

The latest snapshot is durable platform state. Restarting the API does not
clear the displayed proof values when the persistent SQL resource is
available. The values disappear only when no snapshot has been captured or
when the platform database, including its local Docker volume, is reset.
The in-memory proof store is reserved for isolated tests and is not selected by
the running API.

## IG login history page

The IG login history page (`/ig-login/history`) shows retained daily first-successful non-secret login payloads within the 90-day retention window.

It is accessible to all signed-in operators with the `Viewer` role or higher and is listed in the left navigation panel.

### What it shows

- A list of retained daily entries, newest trading day first.
- For each entry:
  - The trading day the retained snapshot corresponds to.
  - The current account identifier at the time of login.
  - The Lightstreamer endpoint, when supplied by the broker.
  - The session expiry time, when returned by the broker.
  - Stored non-secret response headers.
  - The raw non-secret JSON payload from the successful login.

### Empty state

When no retained history has been captured yet — for example, on a fresh environment or before the first successful login — the page shows a clear empty-state message rather than a blank surface.

### Distinction from the status page

| Surface | Shows |
| --- | --- |
| `/status` IG login panel | **Current** login state, latest attempt time, and expandable **latest** successful non-secret payload. |
| `/ig-login/history` | **Retained daily** first-successful snapshots from previous trading days within the 90-day window. |

The history page is for review and troubleshooting of historical login payloads. It is not the source of truth for current auth state.

### Secret safety

The history page only displays non-secret fields. Credentials, session tokens, and equivalent protected values are excluded at the point of capture and are never returned by the history endpoint.

### Manual retry button

The manual retry button is visible only to `Operator` and `Administrator` users on the status page.

It is enabled only when:

- the retry limit has been reached
- the current trading schedule is active
- the session is degraded in a way that allows manual retry
- a retry is not already in progress

When manual retry succeeds, the page displays the new retry-cycle identifier returned by the API.

When manual retry is not allowed, the button stays disabled and the API protects the rule on the server side as well.

### Recent auth events table

The recent auth events section is now lower-priority and collapsed by default.

When expanded, it shows recent auth events filtered from the event history.

Refreshing the status page or expanding recent events is read-only. These
queries do not trigger broker authentication, reconciliation, notifications,
or database writes. On a new environment the status page can report that
runtime state is missing until the supervised startup/reconciliation path has
created the first projection; refreshing the page does not create it. The
status freshness timestamp reflects the last persisted validation, not the
time of the browser request.

Each row includes:

- occurrence time
- event type
- summary

Only redacted event details are exposed.

Sensitive credential, token, authorization, connection, and protected-value
metadata is replaced with `[redacted]` before operational JSON is persisted.
Matching is case-insensitive. Ordinary and unknown metadata remains available
for diagnosis, and raw bearer tokens or sensitive text assignments are scrubbed
by the Infrastructure redaction mechanism.

This table can now show both broker-auth supervision events and operator-session audit events, including sign-in, sign-out, access-denied, and delegated-scope acquisition failures.

## Configuration page

The configuration page shows the immutable platform environment and provides
broker selection under an **Environment** section. The platform value is
deployment-owned and cannot be changed in the UI. Operators and
administrators can request a different available broker catalog record.

The configuration page is the main operator-edit surface.

It is designed for safe review and update of configuration without exposing stored secrets.
It is available only to `Operator` and `Administrator` users.

It now uses grouped accordion sections aligned with the status page so the form remains easier to scan without losing in-progress edits while sections are expanded or collapsed.

## Protected credential and key-ring operations

IG credentials are encrypted with the shared ASP.NET Data Protection key ring
stored in the durable `platformdb` database. Operators can replace credentials
through the configuration page, but existing secret values are never displayed
back to the UI or included in status, audit, notification, or diagnostic data.

The platform rotates Data Protection keys on a 90-day default lifetime while
retaining older keys so existing protected credentials remain decryptable. A
deployment may set `DataProtection:KeyLifetimeDays` to a positive value. Do not
delete the SQL data or key material as a routine troubleshooting action: loss
of the key ring invalidates protected local credentials and cookies, after
which credentials must be entered again and affected browser sessions must
sign in again.

## Authentication administration page

The authentication administration page is an `Administrator`-only surface.

It shows:

- the active authentication provider
- the role claim type used by the app
- the protected API audience expected by bearer validation

The current release does not manage users or roles in-app, so this page is informational rather than a full administration console.

## Configuration sections

### Environments

The environments section displays the immutable platform value (`Desktop`,
`Development`, `Test`, or `Live`) and the selected/applied broker catalog
records. A broker request requires the server-provided warning acknowledgement,
expected selection revision, and an available/capable record. The request is
persisted but applies only after a successful restart; the current process
continues using the applied account and endpoint until then. Viewers cannot
change selection.

Administrators additionally manage named broker records and write-only
credentials. They can create uniquely normalized names, preview retirement,
and retire a record using the server-bound confirmation token, concurrency
token, and exact typed name. Retirement purges mutable broker state and
credentials but retains audit and historical evidence under ordinary
retention. Retired or unavailable records cannot be selected.

Schedule, retry, notification, and credential edits remain separate from
platform identity. New broker records receive the server-owned defaults
snapshot, with notifications disabled.
- UI theme switching is provided from the shared header control rather than from the configuration form

### Trading schedule

The trading schedule section lets the operator review or update:

- start of day
- end of day
- trading days
- weekend behavior
- bank holidays
- time zone

The page accepts comma-separated values for trading days and bank holidays.

The save operation requires a later end time, at least one trading day, and a time zone known by the running platform. The selected environment combination is checked by the Application use case, so the `Test` platform cannot activate the `Live` broker.

At runtime, reconciliation and manual retry use the same Application-owned schedule policy. An inactive schedule blocks activity before broker access, and an active Test platform targeting the Live broker is classified as blocked before provider transport runs.

### Market-category instrument collection

The collection section shows whether the collector is configured or paused,
the applied IG market-data environment, effective and pending frequency, the
next local trading day for a frequency change, the approved daily allowance,
current usage, and the latest safe outcome/failure state.

`InstrumentUpdatesPerDay` defaults to `1` and accepts `1` through `4`. A
frequency change is applied from the next local trading day. Values above one
require a sufficient, operator-approved allowance for that broker
environment; the allowance is shared across category, session, and instrument
HTTP requests and is not equivalent to the frequency setting. Setting the
allowance to zero pauses provider requests. Leaving it unset also leaves the
collector paused. Saving settings does not fetch provider data.

If scheduled collection is waiting for setup, check that usable IG
credentials and a positive approved allowance are saved for the applied
environment. The collector can resume in the current slot on its next check
if the slot is still eligible and has attempts left; no slot reset is needed
for missing setup. If a configured allowance is already spent, that is not
a setup pause. **Due now** means the schedule is due, not that setup is
complete or collection has finished.
A future time marks the next scheduled boundary; check the saved outcome for
work that is already running, pending, or failed.

The worker starts only for a supported applied IG market-data environment and
inside its configured active schedule. It refreshes categories first, then
collects only selected categories still present in that catalogue. Missed
slots are gaps rather than after-hours catch-up. Queued one-off requests from
interest selection, preview, and retry share the same window and allowance.
There is no fixed per-category page or instrument limit; a category whose
complete collection needs more requests than the approved daily allowance
fails until the allowance is raised. The UI reports safe status
for unsupported context, schedule closure, quota exhaustion, provider
unavailability, or invalid/incomplete data without showing payloads or
credentials.

### Retry policy

The retry policy section exposes the operator-managed values used by runtime supervision:

- initial delay seconds
- max automatic retries
- multiplier
- max delay seconds
- periodic delay minutes

The initial delay must be positive, the multiplier must be at least `2`, and max delay must be greater than or equal to initial delay.

Automatic retry timing starts at the configured initial delay and increases by
the configured multiplier for each subsequent attempt. The configured maximum
delay is a hard cap. When a retry cycle resets its attempt counter, timing starts
again at the initial delay. These calculations are owned by the Application
policy; runtime clocks and waiting remain host mechanisms.

### Notifications

The notifications section exposes:

- provider
- email recipient

The supported providers are `RecordedOnly`, `Smtp`, and `AzureCommunicationServicesEmail`.

The application records notification activity even when real delivery transports are not configured.

Notification delivery is best-effort at-least-once. A `Failed`, `Skipped`, or
`TimedOut` record describes the provider attempt and does not confirm recipient
delivery. The next supervised retry can create another attempt, and repeated
attempts are intentionally retained for diagnosis. The platform does not
provide a durable cross-process idempotency key or exactly-once external
delivery guarantee.

### IG credentials

The credentials section uses write-only secret handling.

The operator can see only whether each value is present:

- API key present or missing
- identifier present or missing
- password present or missing

The operator cannot read the stored values.

To replace a secret, the operator enters a new value in the corresponding field and saves the form.

## Save behavior

When the operator saves configuration:

1. the UI sends a `PUT /api/platform/configuration` request
2. the API validates transport shape and maps the request to the Application use case
3. the Application validates configuration invariants before any store or reconciliation call
4. the SQL configuration store atomically persists the configuration, supplied protected credentials, and audit record
5. after a successful commit, the Application dispatches reconciliation so runtime state is refreshed from durable values
6. the API returns a redacted updated configuration snapshot
7. the page reloads from the returned model and shows a save result message

Credential replacements on this page apply to the currently applied broker
environment. To stage credentials for a pending environment selection, an
Administrator can use the Broker Environments page when the target is eligible.
If the applied environment cannot store IG credentials, the page reports a
validation message and does not save the update. Ask an Administrator to correct
the catalog eligibility or apply a supported IG environment, then retry the
credential save on the Configuration page. Administrator assistance is required
because the Broker Environments page is Administrator-only; it is not a
workaround for an ineligible target because it also rejects credential saves
for those targets.
A reconciliation failure after a successful commit is logged for the
background supervisor to retry; it does not undo the save.

Invalid values return the normal validation error surface and leave the existing configuration unchanged. Invalid persisted or bootstrap configuration is an operator error and fails closed at startup; it is not silently replaced with defaults.

A database failure during the local commit leaves the prior configuration and
credential set in place and does not start reconciliation. IG and notification
provider calls occur after the local commit and may be retried by the next
serialized reconciliation if an external effect is interrupted.

If the updated values require restart to take effect at runtime, the page displays restart guidance.

## Operator workflow examples

### Review current status

```mermaid
flowchart TD
    Open[Open /status] --> CheckEnv[Check environment values]
    CheckEnv --> CheckSchedule[Check trading schedule state]
    CheckSchedule --> CheckAuth[Check auth and retry state]
    CheckAuth --> CheckIgLogin[Review current IG login state and latest payload details]
    CheckIgLogin --> ReviewEvents[Review recent auth events]
```

### Review retained IG login history

```mermaid
flowchart TD
    OpenHistory[Open /ig-login/history] --> CheckEntries{Entries present?}
    CheckEntries -->|Yes| ReviewEntry[Review trading day, account, endpoint, and raw payload for each entry]
    CheckEntries -->|No| EmptyState[Empty state shown — no retained history yet]
    ReviewEntry --> ExpandDetails[Expand entry details for full non-secret payload]
```

### Update configuration safely

```mermaid
flowchart TD
    OpenConfig[Open /configuration] --> EditValues[Edit non-secret values]
    EditValues --> ReplaceSecrets[Optionally enter replacement secrets]
    ReplaceSecrets --> Save[Save configuration]
    Save --> Result[Review save message and restart guidance]
```

### Trigger manual retry

```mermaid
flowchart TD
    ViewStatus[Open /status] --> CheckEligibility[Check manual retry button state]
    CheckEligibility -->|Enabled| Trigger[Trigger manual retry]
    Trigger --> Refresh[Page reloads status and events]
    CheckEligibility -->|Disabled| Wait[Wait for automatic retry or change conditions]
```

## Common operator-visible states

| State | What it means |
| --- | --- |
| `Active` | The platform currently considers auth-dependent runtime behavior healthy for the active schedule. |
| `Degraded` | The platform is running, but auth-dependent behavior is impaired. |
| `OutOfSchedule` | The trading schedule is currently inactive, so no active broker connection is expected. |
| `Blocked` | A forbidden combination, such as Test platform plus Live broker, has been prevented. |

## Safety rules surfaced in the UI

The UI reflects these key guardrails:

- anonymous users stay on public content until they sign in
- signed-in users without a required role are sent to the dedicated access-denied page
- stored secrets are never shown after capture
- the live broker option is disabled in the Test platform environment
- manual retry is unavailable until automatic retry exhaustion has occurred
- restart-required state is shown when startup-fixed configuration has changed
- degraded auth state does not make the whole UI unavailable

## Troubleshooting from the UI

### The status page shows `Degraded`

Check these items first:

- whether the trading schedule is active
- whether any credentials are missing
- whether the blocked reason explains the issue
- whether retry scheduling is active
- whether manual retry has become available

### The status page shows `Missing`

`stateAvailability: Missing` means the database has no persisted runtime state
yet. Reading the status page does not create that state and does not contact IG.
The API-owned reconciliation supervisor or an explicit manual/startup command
must establish the first runtime projection. Until then, freshness is shown as
`lastReconciledAtUtc: null`.

Refreshing status or events is safe during this interval: reads do not write,
send notifications, or change authentication transitions.

### The API does not become ready after an upgrade

API startup applies the Infrastructure-owned SQL migration lifecycle, bootstrap
configuration, retention cleanup, and then the initial authentication
reconciliation before readiness can become healthy. A migration or initialization
failure stops startup and keeps `/health/ready` unavailable; this is intentional
and prevents traffic from reaching a partially initialized platform.

If the error reports missing or incompatible migration history, do not delete the
persistent SQL resource as a first response. Follow the explicit database
transition procedure for the affected schema, preserve data where possible, and
restart only after the migration history is compatible.

Migration failure recovery is deliberately explicit:

1. Keep the SQL resource and its existing tables, rows, and migration history.
2. Capture the startup error and inspect the affected schema object and
    `__EFMigrationsHistory` with the approved database procedure.
3. Correct or remove only the incompatible or partial object after confirming
    that the change is safe for the retained data and the target migration.
4. Restart the application. The initializer resumes from the recorded migration
    history, applies the remaining migrations, and then runs bootstrap configuration
    and retention.
5. Confirm that `/health/ready` is healthy before allowing normal traffic.

Do not delete migration history, guess a baseline, or reset a persistent database
to make startup pass. The disposable database reset used by integration tests and
the local Docker reset procedure are not production recovery procedures.

If logs report that platform reconciliation is already owned by another replica,
allow the supervisor to retry on its next tick. This is expected during
overlapping replica startup or manual retry requests. If ownership does not
recover after the owning replica is stopped, inspect SQL connectivity and
connection-pool health before restarting the remaining API replica; the
session-owned lock is released when its SQL connection ends.

An `OutOfSchedule` reason change during normal reconciliation is not a startup
failure and does not require a retry or notification investigation. Genuine
startup migration, configuration, persistence, or policy failures remain
fail-fast: startup does not become ready until the failing condition is
corrected and initialization and reconciliation complete successfully.

### The configuration page says restart is required

This means a startup-fixed setting changed. The new value is persisted, but the currently running runtime state continues using the prior startup-applied environment selection until the next application start.

Changing only schedule, retry, notification, or credential settings does not
produce this guidance when the platform and broker environment selections stay
the same.

### The manual retry button is disabled

This usually means one of these conditions is true:

- the trading schedule is inactive
- the retry limit has not been reached yet
- the session is not in the right degraded state
- a retry is already in progress

### The IG login history page is empty

This is expected when:

- the platform has not yet completed a successful IG login for any retained trading day
- the environment has been freshly provisioned and no first-successful snapshot has been captured
- all retained entries have aged outside the 90-day retention window

To populate history, a successful IG login must occur during an active trading-schedule period. The retention processor removes entries older than the configured `Retention:OperationalRecordsDays` automatically. Entries exactly at the cleanup cutoff remain until a later run, and the current `Latest` snapshot is never removed by age-based cleanup. A missing, invalid, negative, or zero value uses the 90-day default rather than disabling retention.

## Related documents

- [Application overview](application-overview.md)
- [API reference](api-reference.md)
- [Runtime behavior](runtime-behavior.md)

## Account Preferences page

`/account-preferences` is available only to Operators and Administrators. It
shows `Live trailing stops control for the configured account.` The page states
that the control does not authorize real orders or monetary exposure.

Initial load reads SQL state. The settings view is headed `Trailing stops`, shows
the desired value and `Last confirmed`, and places durable warnings directly
under the heading. `Check status` is the explicit command for comparing and
converging IG with the persisted desired value. The configuration view is named
`Trailing stops configuration` and presents the Enabled and Disabled choices
with `Save preferences`.

Save preferences changes IG before the local projection is confirmed. A
successful response refreshes the returned projection without a page reload.
The server owns the account and actor; the browser cannot nominate either.
Indeterminate save outcomes show a safe error such as `Save outcome unknown`.
Check status repairs detected drift when possible and otherwise preserves the
desired value while showing a red durable warning. The separate `Observed
history` view remains read-only evidence of successful checks, recoveries, and
confirmed saves, never a cached live value.

History is bounded and keyset-paged with an opaque cursor. Equal values remain
separate observations, while failed or unknown provider outcomes are not shown
as preference observations. Cursors are partition-bound and invalid membership
is rejected rather than silently restarting from the first page. The feature is
Test-only; Live requires a
separate safety delivery for credentials, authorization, allowance handling,
and monetary-risk controls. Online history retention uses
`Retention:OperationalRecordsDays`; archive/export is deferred.
