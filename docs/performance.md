# Performance & Benchmarking Guide: EricksonLopez.Transaction

> **Architectural zero-allocation hot paths, Native AOT trimming optimizations, connection pool tuning, and BenchmarkDotNet empirical results.**

---

## 1. Zero-Allocation Hot Path Design

`EricksonLopez.Transaction` was engineered from the ground up to introduce negligible latency and minimal memory allocations on the transactional critical path.

### Key Optimization Pillars
1. **`ValueTask` Connection Binding**: `IDbConnectionFactory.CreateConnectionAsync` returns `ValueTask<DbConnection>`, allowing connection factories with pre-warmed pools to complete synchronously with zero Task heap allocations.
2. **Compile-Time Roslyn Logging**: Diagnostic events are emitted using `[LoggerMessage]` source generation, bypassing string concatenation and boxing overhead.
3. **Minimal-Footprint Scopes**: Internal scope trackers (`JoinExistingTransactionScope`, `SavepointTransactionScope`) are lightweight `internal sealed class` implementations minimizing allocation per nested boundary.
4. **Static Immutable Options Presets**: Reusable static singletons (`TransactionOptions.Default`, `TransactionOptions.ReadOnlyMode`, `TransactionOptions.Serializable`) prevent allocating duplicate option records for common configurations.

---

## 2. BenchmarkDotNet Empirical Results

Regression thresholds below come from the committed CI baseline `benchmarks/results/baseline.json` (generated `2026-12-13T16:10:06Z` using `Microsoft.Data.Sqlite` in-memory engine and **BenchmarkDotNet v0.15.8**, `.NET 10.0` Release; `baseline.json` records `MeanNs` and `AllocatedBytes` without an embedded CPU/OS `Environment` object). Note that the committed raw Linux `.NET 10.0.12` report (`benchmarks/results/EricksonLopez.Transaction.Benchmarks.TransactionBenchmarks-report-github.md`) reports `NA` (`Benchmarks with issues`) for `FrameworkTransactionBenchmark` and `FrameworkNestedSavepointBenchmark`.

### A. Coordinator Overhead vs. Raw ADO.NET (`TransactionBenchmarks`)

| Method | Mean | Error | StdDev | Ratio | Gen0 | Gen1 | Allocated |
|---|---:|---:|---:|---:|---:|---:|---:|
| **DirectDbTransactionBenchmark (Baseline)** | 3.679 μs | 0.8057 μs | 0.0442 μs | 1.00 | 0.1259 | 0.0610 | 1.65 KB (1,688 B) |
| **FrameworkTransactionBenchmark** | 4.249 μs | 0.9021 μs | 0.0494 μs | 1.16 | 0.1907 | 0.0916 | 2.52 KB (2,576 B) |
| **FrameworkNestedSavepointBenchmark** | 7.027 μs | 2.2615 μs | 0.1240 μs | 1.91 | 0.4272 | 0.0992 | 5.51 KB (5,640 B) |

*Takeaway: `ExecuteAsync` adds ~0.57 μs (+16%, ~888 B) over raw handwritten ADO.NET while providing ambient `AsyncLocal` context flow, lock-free CAS state machine guarantees, and OpenTelemetry instrumentation.*

---

### B. Nested Scope Execution Comparison (`TransactionScopeBenchmarks`)

| Method | Mean | Error | StdDev | Ratio | Gen0 | Gen1 | Allocated |
|---|---:|---:|---:|---:|---:|---:|---:|
| **SingleTransactionScopeExecution (Baseline)** | 4.419 μs | 2.8716 μs | 0.1574 μs | 1.00 | 0.1907 | 0.0916 | 2.52 KB (2,576 B) |
| **JoinExistingTransactionExecution** | 4.372 μs | 0.3473 μs | 0.0190 μs | 0.99 | 0.2136 | 0.0992 | 2.77 KB (2,840 B) |
| **NestedSavepointTransactionExecution** | 7.128 μs | 1.2108 μs | 0.0664 μs | 1.61 | 0.4272 | 0.0992 | 5.52 KB (5,648 B) |

### C. Dapper Execution Overhead (`DapperExecutionBenchmarks`)

| Method | Mean | Error | StdDev | Ratio | Gen0 | Gen1 | Allocated |
|---|---:|---:|---:|---:|---:|---:|---:|
| **DirectDapperInsert (Baseline)** | 2.626 μs | 0.4590 μs | 0.0252 μs | 1.00 | 0.1106 | — | 1.44 KB (1,472 B) |
| **TransactionContextDapperInsert** | 4.947 μs | 0.7110 μs | 0.0390 μs | 1.88 | 0.2670 | 0.0839 | 3.48 KB (3,560 B) |

---

## 3. Native AOT & Binary Footprint

`EricksonLopez.Transaction` is **Native AOT-ready** (`<IsAotCompatible>true</IsAotCompatible>`, `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>` across runtime assemblies; `Analyzers` is `netstandard2.0` and `Dapper`, `SqlServer`, `Oracle`, and `EntityFrameworkCore` carry `Partial` AOT exemptions under `EX-AOT-PARTIAL` due to upstream driver/ORM reflection).

### Native AOT Engineering Properties
- **Zero Dynamic Code Generation in Core**: State transitions, `AsyncLocal` context propagation, and `[LoggerMessage]` structured logging execute without runtime reflection.
- **Self-Contained Smoke Verification**: Validated in CI via `tests/EricksonLopez.Transaction.AotSmokeTest` (`dotnet publish -r linux-x64 -c Release -p:PublishAot=true`, 49/49 assertions passing).

---

## 4. Database Connection Pool & Dialect Tuning

To maximize throughput and prevent connection pool starvation:

### 1. PostgreSQL (`Npgsql`)
```csharp
// Recommended connection string settings for high throughput:
"Host=localhost;Database=app;Username=postgres;Password=secret;" +
"Pooling=true;Minimum Pool Size=10;Maximum Pool Size=100;" +
"Connection Idle Lifetime=30;Connection Pruning Interval=10;"
```

### 2. Microsoft SQL Server (`Microsoft.Data.SqlClient`)
```csharp
"Server=tcp:localhost,1433;Database=app;User Id=sa;Password=secret;" +
"Max Pool Size=100;Min Pool Size=10;Connect Timeout=15;Encrypt=True;"
```

### 3. SQLite Concurrency Tuning (`Microsoft.Data.Sqlite`)
In multi-threaded read/write workloads with SQLite:
1. Enable **Write-Ahead Logging (WAL)**: `PRAGMA journal_mode = WAL;`
2. Set a **Busy Timeout**: `PRAGMA busy_timeout = 5000;`
3. Use shared cache or a managed singleton connection factory to prevent database file locks.

---

## 5. Staff Engineer Optimization Rules

1. **Avoid Capturing State in Closures**:
   ```csharp
   // ❌ Allocates closure class per invocation:
   int tenantId = 42;
   await txManager.ExecuteAsync(async ctx => await repo.LoadAsync(ctx, tenantId));

   // ✅ Pass state through parameter objects or typed records to facilitate lambda caching.
   ```
2. **Prefer Read-Only Transactions for Queries**:
   ```csharp
   // Instructs the database engine to skip undo log allocation and route to read replicas:
   await txManager.ExecuteAsync(async ctx =>
   {
       return await repo.GetReportDataAsync(ctx);
   }, TransactionOptions.ReadOnlyMode);
   ```
3. **Keep Command Text Parameterized**:
   Never use interpolated string SQL queries (`$"SELECT * WHERE id = {id}"`). Always use parameterized Dapper commands (`new { Id = id }`) to leverage compiled query execution plans in the database engine.
