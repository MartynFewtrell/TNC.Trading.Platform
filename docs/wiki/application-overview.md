Application exposes framework-neutral use cases and ports. Dependency injection registration is owned by the API composition root, so Application receives explicit values and dependencies without depending on ASP.NET Core hosting, configuration, logging, or DI types. Web continues to reference Application only for the shared authentication contract surface; this is a deliberate transitional contract until that surface is relocated or removed.

# Application overview

This document explains the implemented application at a high level so a developer or reviewer can quickly understand its current purpose, boundaries, and major moving parts.

## Purpose

TNC Trading Platform is currently a foundation for safe operator authentication, environment selection, operator-managed configuration, auth-state supervision, and operator visibility.

The implemented application is focused on:

- showing the active platform and broker environment
- authenticating operators through standards-based web sign-in and shared role policies
- storing operator-managed configuration durably
- protecting IG credentials through write-only update flows
- exposing current runtime and retry state through protected API and Blazor surfaces
- capturing and retaining secret-safe IG login snapshot data from successful backend auth transitions
- collecting complete, schedule-gated IG market-category instrument snapshots
  into SQL for protected browsing and future analysis
- recording operational and notification history
- keeping market-data collection separate from trading, recommendations, and
  live streaming

## What is implemented today

### Delivered capabilities

- Aspire-based local orchestration through `src/TNC.Trading.Platform.AppHost`
- Blazor Server operator UI through `src/TNC.Trading.Platform.Web`
- Minimal API backend through `src/TNC.Trading.Platform.Api`
- shared observability and health defaults through `src/TNC.Trading.Platform.ServiceDefaults`
- application feature handlers for platform configuration, schedule gating, runtime state, explicit authentication reconciliation, and auth supervision
- SQL Server persistence for the supported runtime; in-memory persistence is
  reserved for isolated automated tests
- protected credential storage using ASP.NET Core Data Protection
- operational event recording and notification recording
- secret-safe latest IG login snapshot persistence plus one retained first-successful snapshot per trading day
- retry-state tracking, retry-limit handling, and manual retry initiation
- local notification validation through Mailpit when infrastructure containers are enabled
- scheduled market-category and instrument collection for configured,
  supported applied IG market-data environments, with per-environment
  request budgets
- a durable SQL queue for one-off collection when interest is selected, when
  an Operator or Administrator opens a never-collected category (preview), or
  retries a failed collection
- Viewer browsing of saved snapshots and Operator-managed category interest
  and collection frequency/allowance controls

### Current IG Demo connectivity and proof data

The platform now establishes a real authenticated session against the IG Demo REST API on each scheduled auth tick.

After a successful Demo session, the platform performs read-only proof-data queries for account information and open positions as a safe connectivity check. The result is persisted as non-secret proof data and surfaced on the status page and through the API.

This workflow is read-only:

- no trades are placed
- no orders are submitted
- no account-changing or write-capable IG operations are issued

The separate market-data collector refreshes categories before instruments
within the active local trading schedule. Scheduled refreshes collect only
currently interested categories; queued one-off requests also collect a
previewed or retried category without selecting its interest or adding it to
scheduled refreshes. Both share the same daily request allowance, which is
the effective size limit because there is no fixed per-category cap. Every
provider page is validated before a new SQL snapshot is published, and the
last complete snapshot is preserved on failure. Browsing and preference
updates use SQL only. Complete observations are retained online in SQL,
labelled as scheduled or on-demand, without an automatic retention purge;
this history is not yet an analytics API.

The proof data includes the preferred account name, account ID, balance, open-position count, and retrieval timestamp. The platform also continues to expose the operational control plane needed around that connectivity:

- configuration state
- schedule state
- credential presence
- auth degradation and recovery state
- retry policy and retry-cycle visibility
- notification and audit records
- IG Demo login snapshot capture and retained proof data for safe operator review

## Solution projects

| Project | Role |
| --- | --- |
| `src/TNC.Trading.Platform.AppHost` | Aspire composition root for local development. Starts the API and Blazor UI, and optionally SQL Server, Mailpit, and Keycloak. |
| `src/TNC.Trading.Platform.Api` | HTTP service that exposes protected platform status, configuration, event history, manual retry, and admin auth endpoints plus public metadata and health endpoints. |
| `src/TNC.Trading.Platform.Web` | Blazor Server operator UI with a public landing page, protected operator routes, and authentication lifecycle endpoints. |
| `src/TNC.Trading.Platform.Application` | Application-level models, framework-neutral authentication vocabulary, feature handlers, explicit reconciliation and retry workflows, retry policy logic, and schedule evaluation. |
| `src/TNC.Trading.Platform.Infrastructure` | Persistence, credential protection, notification providers, retention processing, and configuration storage. |
| `src/TNC.Trading.Platform.ServiceDefaults` | Shared health, service discovery, resilience, and OpenTelemetry defaults. |
| `test/*` | Unit, integration, functional, and end-to-end test suites. |

## Current system context

```mermaid
flowchart LR
    Operator[Operator] --> Web[Blazor operator UI]
    Web --> Api[Platform API]
    Api --> App[Application services]
    App --> Infra[Infrastructure services]
    Infra --> Db[(SQL Server)]
    Infra --> Notify[Notification providers]
    AppHost[Aspire AppHost] --> Web
    AppHost --> Api
    AppHost --> Db
    AppHost --> Mailpit[Mailpit optional]
```

## Core platform concepts

### Platform environment

`Platform:Environment` is deployment-owned and immutable for the lifetime of a
process. The allow-listed values are `Desktop`, `Development`, `Test`, and
`Live`; an absent or unknown value fails startup closed. Each platform
environment has its own database. The local AppHost supplies `Desktop`.

### Broker environments

Broker environments are named SQL catalog records, not a second application
environment. A catalog ID partitions broker-scoped credentials, profiles,
runtime projections, and current account data within the platform environment's
database. `IG Demo` is the bootstrap record. Administrators can create
additional named records, but a record is selectable or usable only when its
provider adapter reports it capable; unavailable records fail closed before
credential access or network I/O.

Selection stores separate selected and applied catalog IDs. Operators and
administrators can request a selection from `/configuration`, but it applies
only after a successful restart. The current process continues using the
applied environment until then, and the header shows the pending state.

Normal administrator retirement is a server-bound, confirmed **retire and
purge** operation. Credentials, profiles, current projections, and
broker-scoped mutable state are purged; audit, event, notification, account
retrieval, and other historical evidence remains under ordinary retention.
The catalog identity is marked `Retired` for diagnostics and history.

### Trading schedule

The trading schedule controls when the platform considers broker connectivity to be active.

It includes:

- start of day
- end of day
- trading days
- weekend behavior
- bank-holiday exclusions
- time zone

### Operator access model

The current implementation defines three named platform roles:

- `Viewer`
- `Operator`
- `Administrator`

The public landing page is anonymous. The `/status`, `/configuration`, and `/administration/authentication` surfaces then layer progressively stricter role and scope checks on top of the signed-in operator session. ASP.NET Core policy and options registration remains host-local in API and Web; Application supplies only the shared role, scope, claim, provider, and audit vocabulary needed by those hosts.

### Auth state

The auth state expresses the current platform operating condition for broker-connected features.

The main states exposed today are:

- `Active`
- `Degraded`
- `OutOfSchedule`
- `Blocked`
- `Unknown`

### Retry state

When the platform is degraded during an active schedule, it tracks:

- retry phase
- automatic attempt number
- next retry time
- whether the retry limit has been reached
- whether manual retry is available

## Current user experience

The operator UI includes these principal routes:

- `/` is the public landing page and signed-in operator home
- `/status` shows environment, trading schedule, auth state, retry state, and recent auth events for viewer-capable operators
- `/market-categories` shows saved categories and collector status; Operators can manage shared interest
- `/market-categories/{CategoryCode}/instruments` browses a saved snapshot using protected keyset paging, shows collection progress or waiting/failure status, and lets Operators and Administrators preview a never-collected category or retry an eligible failure
- `/configuration` shows editable configuration, secret-presence indicators, and write-only credential update fields for operator-capable users
- `/administration/authentication` shows the admin-only auth summary surface

See [Operator guide](operator-guide.md) for full behavior details.

## Persistence overview

The current implementation persists or models the following record types:

- platform configuration
- protected credentials
- auth runtime state
- auth retry cycles
- IG login snapshots for the latest successful payload and retained daily history
- operational events, including operator authentication audit history
- configuration audits
- notification records
- market-category catalogue, shared interest, collection settings and cycle state
- environment-scoped instrument collection requests and their retained outcomes
- versioned current instrument snapshots and retained complete collection observations

See [Architecture](architecture.md) and [Runtime behavior](runtime-behavior.md) for more detail.

## What is intentionally not in scope yet

The following capabilities are planned at the product level but are not implemented in the application today:

- broker-provider integrations beyond IG
- streaming prices, live-price freshness enforcement, and a general on-demand refresh control for already-collected categories
- strategy execution
- order submission and trade lifecycle management
- end-of-day position flattening
- risk controls beyond environment and auth safety rules

## Recommended next reading

- [Architecture](architecture.md)
- [Operator guide](operator-guide.md)
- [Runtime behavior](runtime-behavior.md)

## Account Preferences feature

The Account Preferences vertical slice separates durable operator intent from
external observation. The current-state store owns the desired Boolean,
configured account, revision, status, retry metadata, and last confirmed value.
The SQL projection is read without contacting IG. Explicit application
commands own IG-first save and body-free Check status compare-and-converge.
The operation store owns recovery across the IG-to-SQL boundary.

Application handlers depend on inward-owned state, gateway, lease, journal,
and login-snapshot ports. Infrastructure supplies the SQL current-state,
audit, journal, and observation stores, SQL lease, IG HTTP adapter, and login
snapshot store. API translates the contracts to protected HTTP routes; Web
renders the desired and last confirmed values independently and applies each
returned projection.

New and migrated installations begin `Unconfigured`; observations are never
promoted into desired intent. Save preferences derives account and actor from
server-side context, confirms the requested value through IG, then persists
the complete local projection. Check status observes IG and converges it to
the persisted desired value. Failures preserve desired intent and expose a
bounded safe warning. No current workflow places trades.
