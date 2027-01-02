# Research brief: Dependency, Aspire and security upgrade

## Answer and scope

- **Current understanding (engineer-confirmed):** The application has open security warnings, and a new Aspire version has been released. The engineer wants to know what it takes to bring the application up to date.
- **Answer:** The upgrade is feasible on .NET 10 LTS. Every target package supports `net10.0`. However, upgrading Aspire alone does not clear the two NuGet vulnerability warnings: Aspire.Hosting 17.0.2 still depends on vulnerable YamlDotNet 18.1.0, and the fix is merged for the unreleased 17.0.3. The fixed versions must be pinned explicitly. The work falls into six areas:
  1. **Toolchain:** SDK 10.0.405 and runtime 10.0.16, a December 2026 security release. Align CI's `setup-dotnet` and the `dotnet-ef` pins with `global.json`.
  2. **Central Package Management:** introduce `Directory.Packages.props` with transitive pinning.
  3. **Security pins:** `YamlDotNet` 18.1.2 and `Microsoft.Bcl.Cryptography` 10.0.16.
  4. **Aspire:** 17.0.0 to 17.0.2. Keycloak hosting moves to `17.0.2-preview.1.26615.6`.
  5. **Package upgrades:**
     - All Microsoft packages to the latest 10.0.x.
     - Minor updates: OpenTelemetry, Playwright, bunit and AngleSharp, Testcontainers, Azure.Identity, Resilience and ServiceDiscovery.
     - Major updates: Radzen.Blazor 13, Scalar.AspNetCore 3, xunit.runner.visualstudio 4, Microsoft.NET.Test.Sdk 18 and coverlet.collector 10.
     - Microsoft.Data.SqlClient goes to 6.1.8, not 8.0.
  6. **Code scanning:** remediate the three open alerts.
- **Boundaries (engineer-confirmed):**
  - Excluded: .NET 11 and the Microsoft 11.x packages, Aspire 17.1 (not yet released), enabling Dependabot, and feature or UI changes beyond those the upgrades force.
  - Local authentication stays on Keycloak in Aspire.
  - Existing tests and repository conventions apply, and `docs/wiki/` is updated for changed versions or guidance.
- **Provenance:** A deliberate `rpir-research` invocation in the RPIR Research role, with the objective: "The current application has a number of security warnings and there is a new version of Aspire. Research what will be required to bring the application up to date." There is no predecessor record.

## Intent and discovery

- **Actual direction and conditions:**
  - **Scope C:** security and patch fixes, plus minor and major package upgrades. This is broader than the recommended options A or B; the engineer accepted the breaking-change risk.
  - **Code-scanning alerts:** in scope (option A).
  - **Microsoft.Data.SqlClient:** 6.1.8 throughout, chosen over the originally scoped 8.0 after evidence showed EF Core 10.0.16 depends on 6.1.8.
  - **Package versions:** managed with Central Package Management (option A).
- **Acknowledgment:** The engineer confirmed the readback ("Yes"). It covered the problem, the outcome, the exclusions and constraints, and the unknowns listed below.

## Evidence and reasoning

| Fact or observation | Source | Relevance / limitation |
| --- | --- | --- |
| `dotnet restore` raises 10 NU1903 (high) warnings: `Microsoft.Bcl.Cryptography` 10.0.15 ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg), JSON/CBOR denial of service, fixed in 10.0.16) and `YamlDotNet` 18.1.0 ([GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h), stack exhaustion, fixed in 18.1.2) | Script Runner restore and `dotnet list package --vulnerable --include-transitive`, 2026-12-31 | Affects the AppHost and the four test projects that reference `Aspire.Hosting.Testing` only. The Api, Web, Infrastructure, Application and ServiceDefaults projects are clean. |
| Aspire.Hosting 17.0.2 depends on `YamlDotNet` 18.1.0 and Microsoft.Extensions 10.0.15 | [aspire.hosting 17.0.2 nuspec](https://api.nuget.org/v3-flatcontainer/aspire.hosting/17.0.2/aspire.hosting.nuspec); [microsoft/aspire#23467](https://github.com/microsoft/aspire/issues/23467) | Upgrading Aspire alone does not fix the warnings. The fix is merged for 17.0.3, which has no release date. |
| The latest stable Aspire is 17.0.2; Keycloak hosting is `17.0.2-preview.1.26615.6`; the installed Aspire CLI is 17.0.2 | NuGet flat-container indexes; `aspire --version` | 17.0.2 lists no security fixes. Since 17.0.1, `dotnet test` uses the generated Microsoft.Testing.Platform entry point for projects that reference `Aspire.Hosting.AppHost` ([releases](https://github.com/microsoft/aspire/releases)). |
| .NET 10.0.16 / SDK 10.0.405 is a security release dated 2026-12-08 | [10.0 releases.json](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json) | The local SDK is 10.0.401 and `global.json` sets 10.0.400 with `latestFeature`. |
| CI installs SDK 10.0.302, below `global.json`'s 10.0.400 | `.github/workflows/ci.yml:29,43,78,132,177`; `global.json:3-4` | This existing inconsistency must be fixed with the SDK bump. Whether CI currently passes is not verified. |
| `dotnet-ef` is pinned to 10.0.15 | `ci.yml:82,181`; `docs/wiki/local-development.md:136,138` | Bump it with EF Core. |
| No `Directory.Packages.props`, `Directory.Build.props`, `NuGet.config` or tool manifest exists; versions are set per project in 16 `.csproj` files | Codebase investigation | Central Package Management is a new build-toolchain baseline (see the ADR section below). |
| EF Core SqlServer 10.0.16 depends on `Microsoft.Data.SqlClient` 6.1.8 | [EF Core SqlServer 10.0.16 nuspec](https://api.nuget.org/v3-flatcontainer/microsoft.entityframeworkcore.sqlserver/10.0.16/microsoft.entityframeworkcore.sqlserver.nuspec) | This is the basis for choosing SqlClient 6.1.8. Version 8.0 brings STS support, changed `MultiSubnetFailover` and pool-timeout defaults, and moves Entra authentication into a separate package ([release notes](https://github.com/dotnet/SqlClient/blob/main/release-notes/8.0/8.0.0.md)). |
| Radzen is used in the Web project: `AddRadzenComponents()`, `RadzenTheme` with the "software" and "software-dark" themes, and 10 component types (Tabs, TabsItem, Row, Column, Button, Icon, Badge, Alert, ProgressBarCircular, Theme) | `PlatformWebUiServiceCollectionExtensions.cs:13`; `Components/App.razor:12,17`; `PlatformThemeState.cs:19,73-76` | No DataGrid, DatePicker, Chart, Markdown or Popup usage, so the listed v11–v13 breaking changes do not apply directly. Radzen 13 targets net9.0, net10.0 and net11.0. |
| Scoped CSS overrides target Radzen's generated `.rz-tabview*` markup, and bUnit tests select on `.rz-tabview` | `AccountPreferences.razor.css:1-30`; `AccountDetails.razor.css:19-48`; `MarketCategoryInstruments.razor.css:21-55`; `MarketCategoryInstrumentsTests.cs:46`; `AccountDetailsTests.cs:87` | This is the most likely visual and test break across Radzen 10 to 13. It already conflicts with `.github/instructions/radzen-blazor.instructions.md`. |
| Scalar uses only `MapScalarApiReference()` with defaults, in Development only; the AppHost links to `/scalar/v1` | `Api/Program.cs:98-102`; `AppHostProjectRegistration.cs:26-30`; AppHost tests | Scalar 3.0 dropped only .NET 8 and 9, and no route or option removals are listed ([changelog](https://raw.githubusercontent.com/scalar/scalar/refs/heads/main/integrations/dotnet/aspnetcore/CHANGELOG.md)). Low risk; confirm by compiling and checking the route. |
| All 10 test projects use xUnit v2 2.9.3 on VSTest. CI and the quality-gate script rely on `--logger trx` and parse the TRX output | `ci.yml:55,101,146,197`; `.github/scripts/Invoke-CleanArchitectureQualityGate.ps1:52-77` | xunit.runner.visualstudio 4.0.2 still runs xUnit v2 on VSTest ([NuGet README](https://www.nuget.org/packages/xunit.runner.visualstudio/4.0.2)). Test SDK 18 removed only legacy runners. coverlet 10.1.1 changes branch totals. |
| OpenTelemetry is configured in ServiceDefaults: logging, ASP.NET Core / HttpClient / Runtime metrics and tracing, and `UseOtlpExporter()` | `src/TNC.Trading.Platform.ServiceDefaults/Extensions.cs` | Versions 1.18–1.22 lower the OTLP maximum request size to 64 MiB, stop following redirects in the exporter, and change baggage flow ([release notes](https://github.com/open-telemetry/opentelemetry-dotnet/raw/refs/heads/main/RELEASENOTES.md)). None of these settings is customised in the repo. |
| Playwright browsers are installed in CI with `playwright.ps1 install --with-deps chromium` | `ci.yml:91,141,191-192` | Version 1.66 runs handlers on a dedicated thread, removes `IPlaywrightAssertions` and changes several behaviours ([release notes](https://playwright.dev/dotnet/docs/release-notes)). Browsers must be reinstalled locally. |
| bunit and AngleSharp have coupled versions; earlier mismatches caused a `TypeLoadException` | [bunit changelog](https://raw.githubusercontent.com/bUnit-dev/bUnit/refs/heads/main/CHANGELOG.md) | Upgrade them together. AngleSharp is referenced directly in Web.UnitTests but no test code uses it, so the direct reference may be removable. |
| Open CodeQL alerts: `cs/exposure-of-sensitive-information` ×2 and `cs/log-forging` ×1 | `gh api .../code-scanning/alerts` | Dependabot alerts are disabled (HTTP 403). |
| Alerts 1 and 2: `message.Recipient`, the operator `EmailTo` address, is logged unmasked | `RecordedNotificationProvider.cs:11-15`; `AzureCommunicationServicesEmailNotificationProvider.cs:46-50`; source `NotificationDispatchPolicy.cs:14-16` | Likely true positives, low severity. The existing pattern of logging `OperationalDataRedactor.RedactedValue` at `NotificationDispatcher.cs:80-85` can be reused. |
| Alert 3: the redirect `destination` built from `NavigationManager.Uri` is logged | `RedirectToAuthorizationOutcome.razor:22,31-34`; `PlatformAuthorizationRedirectResolver.cs:17-26` | Likely a false positive, because the value is URL-encoded before logging. Removing or sanitising the logged value is still a cheap fix. |

### Patterns and options

- **Version pinning:** The engineer selected Central Package Management (`Directory.Packages.props` with `CentralPackageTransitivePinningEnabled`). Direct per-project overrides were the alternative; they give a smaller diff but repeat the pins and allow versions to drift.
- **SqlClient:** The engineer selected 6.1.8 throughout. Version 8.0 throughout was rejected because EF Core 10 does not support it, and 8.0 in the tests only was rejected because tests would then differ from production.
- **Code-scanning fixes (recommended, routine):**
  - Alerts 1 and 2: log `OperationalDataRedactor.RedactedValue`, or drop `{Recipient}` as `SmtpNotificationProvider` already does.
  - Alert 3: log a fixed outcome label plus `IsAuthenticated` instead of `destination`.
  - Both approaches reuse existing patterns. A redaction library (`Microsoft.Extensions.Compliance.Redaction`) is not recommended because it would add a new logging-pipeline dependency.
- **Radzen tab styling:** Preferably replace the `.rz-tabview` `::deep` overrides with supported `--rz-tabs-*` CSS variables or component parameters if Radzen 13 changes the markup. The other option is to update the selectors in place. This decision depends on the markup observed after the upgrade.
- **Test platform:** Stay on xUnit v2 with VSTest. The upgraded runner, Test SDK and coverlet all support it. Migrating to xUnit v3 or Microsoft.Testing.Platform is not in scope.

### Assumptions and risks

- **Assumption:** The security pins can be removed once Aspire 17.0.3 ships. Plan should record this as a follow-up rather than wait for the release.
- **Risk:** Radzen 10 to 13 may change the tab markup or CSS variables. That would break the scoped styles and the bUnit selectors, and it needs visual checking on both themes.
- **Risk:** Since 17.0.1, Aspire runs `dotnet test` for projects that reference `Aspire.Hosting.AppHost` through the Microsoft.Testing.Platform entry point. The interaction with xUnit v2/VSTest test projects that reference `Aspire.Hosting.Testing`, and with the TRX logger, is unverified.
- **Risk:** Playwright 1.66 runs handlers on a dedicated thread, so any blocking `.Result` or `.Wait()` call in E2E or functional tests could deadlock or fail.
- **Risk:** coverlet 10.1.1 changes branch-coverage totals. Any coverage threshold may need revisiting; no threshold was found in CI.
- **Security note:** The recipient email address is also stored unmasked in `NotificationRecordEntity.Recipient` and in operational event JSON (`NotificationDispatcher.cs:49,66-72`). That looks deliberate, and it is outside the three alerts, so it is out of scope.

### ADR inputs and remaining gaps

- **Readiness evidence:**
  - The viable mechanism is established. All target versions support `net10.0`. The fixed security versions are published (YamlDotNet 18.1.2, Microsoft.Bcl.Cryptography 10.0.16). Central Package Management with transitive pinning is a standard NuGet feature. EF Core 10.0.16 is consistent with SqlClient 6.1.8.
  - The engineer's actual selections are recorded above, including option C, which was broader than the recommendation.
  - **Execution-dependent residual facts.** Each tests the supported upgrade mechanism and can only be settled by an authorised build or test run during Implement:
    - Build success after each upgrade group.
    - Radzen 13 tab markup.
    - The Aspire 17.0.1 test entry point combined with xUnit v2/VSTest/TRX.
    - Playwright 1.66 threading in E2E and functional tests.
    - The Scalar 3 route.
    - Whether the three CodeQL alerts close after re-analysis.

    Research is source-read-only, so none of these can be established without editing package references.
- **Architectural choices:**
  - **AC-1, Central Package Management:**
    - **Drivers:** one place for versions and for transitive security pins; no version drift.
    - **Alternatives:** per-project direct overrides (selected against).
    - **State:** selected by the engineer.
    - **Conditions:** add transitive pins for YamlDotNet and Microsoft.Bcl.Cryptography; remove them when Aspire 17.0.3 ships.
    - **Affected work:** all 16 `.csproj` files, plus a new `Directory.Packages.props`.
    - **ADR evidence:** none exists in `docs/adr/` (which holds 001–005, all Market Categories). Plan should prepare a Proposed ADR following the `docs/adr/NNN-kebab-title.md` convention.
  - **AC-2, Microsoft.Data.SqlClient support line:**
    - **Drivers:** alignment with EF Core 10.0.16, LTS support, and tests that match production.
    - **Alternatives:** 8.0 throughout, or 8.0 in the tests only (both rejected).
    - **State:** 6.1.8 selected by the engineer.
    - **Affected work:** `Infrastructure.IntegrationTests` and the central version entry.
    - **ADR:** Plan should decide whether this needs a short ADR or can be recorded within the AC-1 ADR. It is a data-access dependency-baseline choice.
  - **Context-assessed and routine changes, no new ADR proposed:**
    - Staying on .NET 10 LTS follows existing repository policy (`.github/copilot-instructions.md`).
    - Staying on xUnit v2/VSTest keeps the existing baseline.
    - Radzen 13 and Scalar 3 keep the existing technology choices; Radzen is already the repository standard (`radzen-blazor.instructions.md`).
    - The code-scanning fixes reuse existing redaction patterns.
- **Factual gaps:**
  - **Whether CI currently passes with SDK 10.0.302:** check a recent CI run; it is superseded once `setup-dotnet` is aligned.
  - **The Aspire 17.0.3 release date:** monitor [microsoft/aspire#23467](https://github.com/microsoft/aspire/issues/23467).
  - **Notes for Radzen 13.1–13.8, Playwright 1.59 and 1.66.1, and the OpenTelemetry instrumentation packages:** not read. The run-based checks above are the effective test.

## Recommendation and validation

- **Recommended approach:** Plan the upgrade as ordered, separately validated groups:
  1. Toolchain: `global.json` 10.0.405, CI `setup-dotnet` aligned to `global.json`, and `dotnet-ef` pins.
  2. Central Package Management, with no version changes, so it can be checked in isolation.
  3. Security pins and Aspire 17.0.2 / Keycloak preview, so the warnings are cleared early.
  4. Microsoft 10.0.x packages and SqlClient 6.1.8.
  5. Minor upgrades: OpenTelemetry, Resilience, ServiceDiscovery, Azure.Identity, Testcontainers.
  6. Test tooling: Test SDK 18, runner 4, coverlet 10, bunit with AngleSharp, Playwright 1.66 with a browser reinstall.
  7. Scalar 3.
  8. Radzen 13, with CSS, bUnit and visual checks.
  9. The code-scanning fixes, with tests.
  10. Wiki updates in `local-development.md` and `testing-and-quality.md`.

  Success means: restore has no NU19xx warnings, the solution builds, all test suites pass, the app starts under Aspire with Keycloak and SQL, both Radzen themes render correctly, and `/scalar/v1` loads. This recommendation is not implementation approval.
- **Checks performed:** `dotnet --list-sdks`, `dotnet restore`, `dotnet list package --vulnerable/--outdated`, `aspire --version` and the code-scanning API (all passed). The Dependabot API was unavailable (alerts disabled).
- **Checks not run:** no build or test run against upgraded versions, because that would require editing package references, which is outside Research. Static inspection does not establish runtime behaviour.
- **Questions:** None outstanding for Research. Plan resolves the ADR destination and grouping for AC-1 and AC-2.

## Identity, physical outcome and next action

- **Subject and version:** Dependency, Aspire and security upgrade. Research brief, first saved version, 2026-12-31.
- **Lifecycle folder:** `docs/copilot/003-dependency-and-security-upgrade/`. It was created by RPIR Script Runner after absence and containment checks; the `docs/copilot/` parent already existed.
- **Physical brief:** `docs/copilot/003-dependency-and-security-upgrade/001-research-brief.md`.
- **Transition:** Select the RPIR Plan coordinator and deliberately request planning with this inspected brief.
