# EricksonLopez.Transaction — Build, Quality & CI/CD Specification

> **Copyright © Erickson Lopez. MIT License.**  
> **Author:** Erickson Lopez ([ericksonlopezf@gmail.com](mailto:ericksonlopezf@gmail.com))  
> **Repository:** [github.com/ericksonlopezf/dotnet-transaction](https://github.com/ericksonlopezf/dotnet-transaction)

---

## 1. Build Pipeline Lifecycle

The continuous integration and build verification pipeline enforces strict automated quality gates. Mutation testing is decoupled from PR CI to maintain rapid feedback cycles and is enforced as an **asynchronous deferred quality gate on `main`** and a **conditional validation gate on release** matching the `EricksonLopez.SqlBuilder` architecture:

```mermaid
flowchart TD
    subgraph PR_CI ["PR Fast Gate (.github/workflows/ci.yml)"]
        A["Pull Request"] --> B["1. Repo Compliance Audit (scripts/verify-compliance.ps1)"]
        B --> C["2. Build, Test & Coverage (net10.0)"]
        C --> D["3. Codecov Upload (Cobertura Coverage)"]
        C --> E["4. Native AOT Smoke Test (linux-x64 Self-Contained Binary)"]
        E --> F["PR Merge Eligible (No Stryker Blocking Gate)"]
    end

    subgraph Main_Mutation ["Async Deferred Quality Gate (.github/workflows/mutation-testing.yml)"]
        G["Push to main / Weekly Cron / Dispatch"] --> H["Stryker Matrix: 15 Packages (Timeout: 180m)"]
        H --> I["Record Package Summaries (HTML/JSON Artifacts)"]
        I --> J["Consolidated Quality Gate Job"]
        J --> K["Publish Commit Status (mutation-testing/stryker >= 95%)"]
    end

    subgraph ReleaseFlow ["Release Pipeline (.github/workflows/publish.yml)"]
        L["Release Please / Published Release"] --> M["Verify Mutation Gate (scripts/verify-mutation-gate.js)"]
        M -->|"Evidence Valid & Fresh <= 7d & No src Drift"| N["Reuse main Result (needs_stryker=false)"]
        M -->|"Expired > 7d, src Drift, or Missing"| O["Run Stryker Conditionally (needs_stryker=true)"]
        N --> P["Pack Packages -c Release"]
        O -->|"Score >= 95%"| P
        O -->|"Score < 95%"| Q["Release Blocked"]
        P --> R["Push to NuGet.org"]
    end
```

---

## 2. Centralized MSBuild Configuration (`Directory.Build.props`)

Build and packaging rules are centrally declared in `Directory.Build.props`:

```xml
<Project>
  <PropertyGroup>
    <TargetFramework Condition="'$(TargetFramework)' == ''">net10.0</TargetFramework>
    <LangVersion>14.0</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <WarningLevel>5</WarningLevel>
    <AnalysisLevel>10.0-recommended</AnalysisLevel>
    <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
    <NuGetAudit>true</NuGetAudit>
    <NuGetAuditMode>all</NuGetAuditMode>
    <NuGetAuditLevel>low</NuGetAuditLevel>
    <GenerateDocumentationFile Condition="!$(MSBuildProjectDirectory.Contains('tests')) and !$(MSBuildProjectDirectory.Contains('benchmarks')) and !$(MSBuildProjectDirectory.Contains('samples'))">true</GenerateDocumentationFile>

    <!-- Native AOT & Trimming Mandate (excluded for Analyzer/test/sample/benchmark dirs) -->
    <IsAotCompatible Condition="'$(IsAotCompatible)' == '' and !$(MSBuildProjectDirectory.Contains('tests')) and !$(MSBuildProjectDirectory.Contains('benchmarks')) and !$(MSBuildProjectDirectory.Contains('samples')) and !$(MSBuildProjectDirectory.Contains('Analyzer'))">true</IsAotCompatible>
    <EnableTrimAnalyzer Condition="'$(EnableTrimAnalyzer)' == '' and '$(IsAotCompatible)' != 'false' and !$(MSBuildProjectDirectory.Contains('tests')) and !$(MSBuildProjectDirectory.Contains('benchmarks')) and !$(MSBuildProjectDirectory.Contains('samples')) and !$(MSBuildProjectDirectory.Contains('Analyzer'))">true</EnableTrimAnalyzer>
    <DisableRuntimeMarshalling>true</DisableRuntimeMarshalling>

    <!-- Strong Naming (PublicSign=true locally by default; publish.yml sets PublicSign=false with SNK_KEY) -->
    <SignAssembly Condition="'$(STRYKER_MUTATION_RUN)' == 'true'">false</SignAssembly>
    <SignAssembly Condition="'$(STRYKER_MUTATION_RUN)' != 'true' and Exists('$(MSBuildThisFileDirectory)EricksonLopez.snk')">true</SignAssembly>
    <PublicSign Condition="'$(SignAssembly)' == 'true' and '$(PublicSign)' == ''">true</PublicSign>
    <AssemblyOriginatorKeyFile Condition="'$(SignAssembly)' == 'true' and Exists('$(MSBuildThisFileDirectory)EricksonLopez.snk')">$(MSBuildThisFileDirectory)EricksonLopez.snk</AssemblyOriginatorKeyFile>

    <!-- SourceLink and Symbol Packaging -->
    <PublishRepositoryUrl>true</PublishRepositoryUrl>
    <EmbedUntrackedSources>true</EmbedUntrackedSources>
    <IncludeSymbols>true</IncludeSymbols>
    <SymbolPackageFormat>snupkg</SymbolPackageFormat>
    <PackageReadmeFile>README.md</PackageReadmeFile>
  </PropertyGroup>
</Project>
```

---

## 3. GitHub Actions Workflows Inventory

The repository defines 10 specialized GitHub Actions workflows:

| Workflow | File | Trigger | Purpose / Key Jobs |
|---|---|---|---|
| **Continuous Integration** | `.github/workflows/ci.yml` | `push`, `pull_request` (`main`, `develop`) | Fast PR entry point calling compliance, build-test, and AOT smoke test. **Stryker is omitted** to preserve fast PR turnaround. |
| **Build & Test** | `.github/workflows/dotnet-build-test.yml` | `workflow_call`, `workflow_dispatch` | Restores, builds Release, executes tests on .NET 10 LTS, collects Cobertura coverage, and uploads to Codecov. |
| **Native AOT Smoke Test** | `.github/workflows/aot-smoke-test.yml` | `workflow_call`, `push` (`main`, `develop`), `pull_request` (`main`, `develop`), `workflow_dispatch` | Publishes `EricksonLopez.Transaction.AotSmokeTest` as self-contained Linux-x64 binary and runs all 49 AOT assertions. |
| **Mutation Testing** | `.github/workflows/mutation-testing.yml` | `push` (`main`), Weekly Monday cron (`0 4 * * 1`), `workflow_dispatch`, `workflow_call` | Runs Stryker.NET across 15-package matrix, records scores, aggregates quality gate, and posts `mutation-testing/stryker` commit status. |
| **Publish Packages** | `.github/workflows/publish.yml` | `push` (tags `v*.*.*`), `workflow_dispatch` | Validates mutation gate for target commit SHA via `scripts/verify-mutation-gate.js` with conditional Stryker execution, signs with Strong Name, generates Sigstore provenance attestation, and publishes to NuGet via OIDC. |
| **Repository Compliance** | `.github/workflows/repo-compliance.yml` | `workflow_call`, `pull_request`, `workflow_dispatch` | Runs `scripts/verify-compliance.ps1` enforcing architectural and governance rules. |
| **Release Please** | `.github/workflows/release-please.yml` | `push` (`main`) | Automates Semantic Versioning releases and triggers `publish.yml` via workflow dispatch. |
| **Benchmarks** | `.github/workflows/benchmarks.yml` | `workflow_call`, `workflow_dispatch` | Executes on-demand BenchmarkDotNet suites and uploads markdown summaries to GitHub step summaries. |
| **Benchmark Regression Gate** | `.github/workflows/benchmark-regression-gate.yml` | `pull_request` on `src/**` & `benchmarks/**` | Compares PR benchmark performance against committed baselines with a 10% regression threshold gate. |
| **Weekly Benchmarks** | `.github/workflows/weekly-benchmarks.yml` | Weekly Sunday cron (`0 2 * * 0`), `workflow_dispatch` | Cross-TFM benchmark suite run; commits updated baselines to `benchmarks/results/`. |

---

## 4. Required CI/CD Secrets

| Secret Name | Referenced In | Purpose |
|---|---|---|
| `SNK_KEY` | `ci.yml`, `dotnet-build-test.yml`, `aot-smoke-test.yml`, `benchmark-regression-gate.yml`, `benchmarks.yml`, `publish.yml`, `weekly-benchmarks.yml` *(7 workflows; omitted in `mutation-testing.yml`, `release-please.yml`, `repo-compliance.yml`)* | Base64-encoded strong naming private key decoded to `EricksonLopez.snk` with `PublicSign=false` (`publish.yml` shreds `EricksonLopez.snk` post-pack; `Directory.Build.props` defaults `PublicSign=true` for local public-key signing via `EricksonLopez.public.snk`) |
| `CODECOV_TOKEN` | `ci.yml`, `dotnet-build-test.yml`, `publish.yml` | Authentication token for uploading Cobertura coverage reports to Codecov. |
| `SONAR_TOKEN` | `ci.yml`, `dotnet-build-test.yml` | SonarCloud token for static code analysis and quality gate reporting. |
| `GITHUB_TOKEN` | `dotnet-build-test.yml`, `mutation-testing.yml`, `release-please.yml` | GitHub authentication token for status check reporting, PR releases, and workflow automation. |

> **Supply Chain Note**: NuGet package publishing does NOT use static API key secrets. Publishing is authenticated via **NuGet Trusted Publishing (OIDC)** using `NuGet/login@8d196754b4036150537f80ac539e15c2f1028841` (`v1.2.0`) with GitHub Actions identity tokens, combined with **Sigstore Provenance Attestation** (`actions/attest-build-provenance@4d101475d8b20a2381f78447822ac1eab6504dd8`, `v4.2.2`).

---

## 5. Automated Quality Gates

| Quality Gate | Tool / Mechanism | Target Threshold | Enforced Invariant |
|---|---|---|---|
| **Compilation Safety** | Roslyn Compiler | `0 Warnings, 0 Errors` | `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` |
| **XML Documentation** | Roslyn XML Generator | `100% Coverage` | `CS1591` treated as error across all production packages |
| **Native AOT & Trimming** | IL Trim Analyzers | `0 Trimming Warnings` | `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>` + `AotSmokeTest` (49/49 passing) |
| **Architectural Boundaries** | BCL `System.Reflection` | `100% Passing` | Enforces layer boundaries and pure abstraction segregation |
| **Mutation Testing** | Stryker.NET | `>= 95% Mutation Score` | Matrix configuration with break threshold at 95% (`mutation-testing/stryker`) |
| **Release Mutation Gate** | `scripts/verify-mutation-gate.js` | `>= 95% Mutation Score` | Verifies target commit SHA passed mutation testing or triggers conditional execution |
| **Compliance Auditor** | `scripts/verify-compliance.ps1` | `0 Violations` | Checks kebab-case docs, single-type files, copyright headers, and zero `[Obsolete]` |
| **Executable Reference** | Official Showcase | `12/12 Levels Passing` | Verified via `--all` batch execution (Levels 00 to 11) |

---

## 6. Mutation Testing Matrix & Release Quality Gate Architecture

### 6.1. Strategy Overview

1. **Non-Blocking PRs**: Pull Requests execute fast unit tests and coverage analysis, never running full Stryker suites.
2. **Asynchronous `main` Gate**: Pushes to `main` trigger `mutation-testing.yml`. If a new commit arrives on `main`, `concurrency` cancels the superseded run to conserve compute.
3. **Execution Depth Selection**: `workflow_dispatch` and `workflow_call` allow triggering with configurable depth profiles (`Standard`, `Basic`, `Advanced`) and optional single-package filters.
4. **Timeout Configuration**: Configured with `timeout-minutes: 180` per matrix job, accommodating comprehensive .NET 10 mutation runs exceeding 60 minutes without false-positive cancellations.
5. **Conditional Pre-Release Validation**: `publish.yml` queries the GitHub Commit Status API for `mutation-testing/stryker`.
   - If valid, fresh (≤ 7 days TTL), and zero `src/` drift: reuses existing evidence (`needs_stryker=false`).
   - If missing, expired (> 7 days), or code drift in `src/`: executes Stryker conditionally (`needs_stryker=true`).
   - Release condition:
     ```yaml
     if: |
       always() &&
       (needs.mutation-gate-check.result == 'success') &&
       (
         (needs.mutation-gate-check.outputs.needs_stryker == 'false' && needs.mutation-gate-check.outputs.can_proceed == 'true') ||
         (needs.mutation-gate-check.outputs.needs_stryker == 'true' && needs.stryker-gate.result == 'success')
       )
     ```

### 6.2. Five Core Release Gate Questions

The release gate script (`scripts/verify-mutation-gate.js`) programmatically answers:

```text
1. Which commit was analyzed?        -> Commit SHA evaluated by Stryker
2. When?                             -> Timestamp of the mutation run
3. What mutation score was achieved? -> Actual mutation score percentage
4. Did it exceed the break threshold? -> Evaluation against break threshold (>= 95%)
5. Can the release proceed?          -> PERMITTED (>= 95%) vs BLOCKED (< 95%)
```

### 6.3. Threshold Policy & Single Source of Truth

Thresholds are centralized across all 15 package-specific configuration files:

```json
{
  "thresholds": {
    "high": 100,
    "low": 98,
    "break": 95
  }
}
```

- **`>= 100%`**: `✅ HIGH`
- **`>= 98% && < 100%`**: `🟡 LOW`
- **`>= 95% && < 98%`**: `🟠 WARNING` (Allowed for release, non-breaking)
- **`< 95%`**: `❌ FAILED` (Hard quality gate block)

### 6.4. Matrix Configuration Files

1. `stryker-core-config.json` (`EricksonLopez.Transaction`)
2. `stryker-abstractions-config.json` (`EricksonLopez.Transaction.Abstractions`)
3. `stryker-dapper-config.json` (`EricksonLopez.Transaction.Dapper`)
4. `stryker-postgresql-config.json` (`EricksonLopez.Transaction.PostgreSql`)
5. `stryker-sqlserver-config.json` (`EricksonLopez.Transaction.SqlServer`)
6. `stryker-mysql-config.json` (`EricksonLopez.Transaction.MySql`)
7. `stryker-mariadb-config.json` (`EricksonLopez.Transaction.MariaDb`)
8. `stryker-oracle-config.json` (`EricksonLopez.Transaction.Oracle`)
9. `stryker-sqlite-config.json` (`EricksonLopez.Transaction.Sqlite`)
10. `stryker-result-config.json` (`EricksonLopez.Transaction.Result`)
11. `stryker-testing-config.json` (`EricksonLopez.Transaction.Testing`)
12. `stryker-analyzers-config.json` (`EricksonLopez.Transaction.Analyzers`)
13. `stryker-efcore-config.json` (`EricksonLopez.Transaction.EntityFrameworkCore`)
14. `stryker-mediator-config.json` (`EricksonLopez.Transaction.Mediator`)
15. `stryker-resilience-config.json` (`EricksonLopez.Transaction.Resilience`)

---

## 7. Compliance Verification Script (`scripts/verify-compliance.ps1`)

The repository includes a PowerShell compliance auditor that verifies:
1. **Documentation Naming**: Kebab-case naming for all markdown files under `docs/`.
2. **Zero Obsolete APIs**: No `[Obsolete]` attribute usages in `src/`.
3. **Canonical MIT Header**: Presence of `// Copyright © Erickson Lopez. MIT License.` on line 1 of every `.cs` file.
4. **One Type Per File**: Exactly one top-level type declared per `.cs` file in `src/`.
5. **GitHub Identity URLs**: Target links pointing to `ericksonlopezf/dotnet-transaction`.
6. **Normalized Security Email**: Maintainer email referencing `ericksonlopezf@gmail.com`.
7. **Zero Prohibited Suppressions**: No unauthorized `<NoWarn>` suppressions.
8. **NuGet Package Metadata**: Verification of `<PackageIcon>`, `<PackageReadmeFile>`, and `<TreatWarningsAsErrors>`.
9. **Analyzer Severity Mapping**: Presence of mandatory rules in `.editorconfig`.

Execution:
```powershell
pwsh -File scripts/verify-compliance.ps1
```
