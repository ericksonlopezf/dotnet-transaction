# EricksonLopez.Transaction — Architecture Specification

> **Copyright © Erickson Lopez. MIT License.**  
> **Author:** Erickson Lopez ([ericksonlopezf@gmail.com](mailto:ericksonlopezf@gmail.com))  
> **Repository:** [github.com/ericksonlopezf/dotnet-transaction](https://github.com/ericksonlopezf/dotnet-transaction)

---

## 1. System Overview & Problem Statement

In modern distributed and modular .NET enterprise applications, managing relational transaction boundaries across Clean Architecture layers presents recurring challenges:
- **Scattered Connection Lifecycles**: Uncoordinated creation of `DbConnection` instances leads to connection pool exhaustion and accidental multi-transaction split-brain states.
- **Leaky Transaction Ownership**: Repositories initiating their own transactions prevent higher-level application services from orchestrating atomic business workflows spanning multiple domain aggregates and infrastructure tables.
- **Result Pattern Failure Commit**: Functional programming patterns returning `Result<T>` or `Result.Failure` do not throw exceptions. Without explicit framework support, standard `try/catch` transactional blocks mistakenly proceed to commit corrupted partial state upon functional error returns.
- **Nested Boundary Impedance Mismatch**: ADO.NET throws exceptions when attempting nested `BeginTransactionAsync()` calls on active connections, while legacy `TransactionScope` attempts dangerous escalation to distributed Two-Phase Commit (2PC / MSDTC).
- **Commit Ambiguity Disconnects**: Network drops occurring during the physical `COMMIT` phase leave client applications uncertain whether state was persisted or aborted.

`EricksonLopez.Transaction` solves these problems by providing an explicit, composable, zero-reflection, and observable transaction coordination framework built natively on top of `DbConnection` and `DbTransaction`.

---

## 2. Package Topology & Dependency Architecture

The framework is architected with strict package segregation across three tiers (Pure Abstractions, Core Engine, and Integration/Dialect Extensions):

```mermaid
flowchart TD
    subgraph Tier0 ["Tier 0: Pure Abstractions"]
        Abs["EricksonLopez.Transaction.Abstractions (Pure BCL)"]
    end

    subgraph Tier1 ["Tier 1: Core Engine"]
        Core["EricksonLopez.Transaction (TransactionManager, Autonomous, DeferredUoW, Diagnostics)"]
    end

    subgraph Tier2Integrations ["Tier 2: Ecosystem Integrations"]
        Dapper["EricksonLopez.Transaction.Dapper (CommandDefinition, QueryMultiple)"]
        ResultPkg["EricksonLopez.Transaction.Result (ExecuteResultAsync)"]
        Testing["EricksonLopez.Transaction.Testing (FakeTransactionManager, FakeAutonomousTransactionRunner)"]
        Mediator["EricksonLopez.Transaction.Mediator (TransactionPipelineBehavior)"]
        EFCore["EricksonLopez.Transaction.EntityFrameworkCore (UseTransactionAsync)"]
        Resilience["EricksonLopez.Transaction.Resilience (HandleAmbiguousCommit)"]
        Analyzers["EricksonLopez.Transaction.Analyzers (Roslyn ELT001)"]
    end

    subgraph Tier2Dialects ["Tier 2: Relational Dialect Providers"]
        PG["EricksonLopez.Transaction.PostgreSql (NpgsqlDataSource, PostgreSqlTransactionManager)"]
        MSSQL["EricksonLopez.Transaction.SqlServer (SqlClient, Error 1205 and 3960)"]
        MySQL["EricksonLopez.Transaction.MySql (MySqlConnector, Error 1213 and 1205)"]
        MariaDB["EricksonLopez.Transaction.MariaDb (MySqlConnector, Error 1213 and 1205)"]
        Oracle["EricksonLopez.Transaction.Oracle (ODP.NET, ORA-00060 and ORA-08177)"]
        Sqlite["EricksonLopez.Transaction.Sqlite (Microsoft.Data.Sqlite, SQLITE_BUSY and LOCKED)"]
    end

    Core --> Abs
    Dapper --> Abs
    ResultPkg --> Abs
    Testing --> Abs
    Mediator --> Abs
    EFCore --> Abs
    Resilience --> Abs
    Analyzers --> Abs

    PG --> Abs
    PG --> Core
    MSSQL --> Abs
    MSSQL --> Core
    MySQL --> Abs
    MySQL --> Core
    MariaDB --> Abs
    MariaDB --> Core
    Oracle --> Abs
    Oracle --> Core
    Sqlite --> Abs
    Sqlite --> Core
```

---

## 3. End-to-End System Flow (Archetype II Functional Map)

The following diagram illustrates the complete execution flow from application entry point down to lazy or eager acquisition, physical persistence, telemetry/enlistment evaluation, confirmation, and deterministic cleanup:

```mermaid
flowchart LR
    subgraph EntryPoint ["1. Application Entry and Mediation"]
        CMD["Controller / API Endpoint / Worker"] --> PIPE["TransactionPipelineBehavior&lt;TRequest, TResponse&gt;"]
    end

    subgraph AcquisitionLayer ["2. Boundary and Resource Acquisition"]
        PIPE --> TM["ITransactionManager (Eager or Deferred)"]
        TM --> CTX["Ambient AsyncLocal&lt;ITransactionContext&gt;"]
        CTX --> INTERCEPT["ITransactionLifecycleInterceptor.OnTransactionOpenedAsync()"]
    end

    subgraph PersistenceLayer ["3. Persistence Execution"]
        INTERCEPT --> REPO1["Order Repository (Dapper TransactionDapperExtensions)"]
        INTERCEPT --> REPO2["Inventory Repository (EF Core UseTransactionAsync)"]
        INTERCEPT --> OUTBOX["Transactional Outbox Enlistment"]
        REPO1 --> DB[("Relational Database Engine")]
        REPO2 --> DB
        OUTBOX --> DB
    end

    subgraph ConfirmationLayer ["4. Outcome and State Transition"]
        DB --> COMMIT{"Physical COMMIT or Result Evaluation"}
        COMMIT -->|"Success"| CONFIRM["Run AfterCommitAsync() and RecordCommitted()"]
        COMMIT -->|"Socket Drop"| AMBIGUOUS["Throw TransactionCommitException (IsAmbiguous = true)"]
        COMMIT -->|"Fault or Result.IsFailure"| ROLLBACK["Execute ROLLBACK and AfterRollbackAsync()"]
    end

    subgraph CleanupLayer ["5. Deterministic Release"]
        CONFIRM --> CLEANUP["Restore AsyncLocal and Dispose if OwnsConnection"]
        AMBIGUOUS --> CLEANUP
        ROLLBACK --> CLEANUP
    end
```

---

## 4. Core Types Design & Public Contracts

### 67 Public Types Summary Across 15 Packages

The public API is divided into 15 packages (see [`docs/showcase/api-inventory.md`](showcase/api-inventory.md) for the complete 9-column AST inventory). Key contracts include:

| Interface / Type | Package | Responsibility |
|---|---|---|
| `ITransactionManager` | `Abstractions` | Primary Coordinator: orchestrates automatic (`ExecuteAsync`) and explicit (`BeginAsync`) transaction boundaries. |
| `ITransaction` | `Abstractions` | Transaction Lifecycle Handle: encapsulates explicit `CommitAsync`, `RollbackAsync`, and `CreateSavepointAsync` controls. |
| `ITransactionContext` | `Abstractions` | Ambient Context Handle: exposes active `Connection`, `Transaction`, `State`, cancellation tokens, `IsRollbackOnly`, and enlistments. |
| `IDeferredTransactionContext` | `Abstractions` | Deferred Context Handle: adds non-materializing inspection (`IsMaterialized`, `ActiveConnection`, `ActiveTransaction`) and `EnsureMaterializedAsync`. |
| `IDeferredTransactionUnitOfWork` | `Abstractions` | Unit-of-Work Contract: coordinates `EnsureTransactionAsync` and `BeginExplicitTransactionAsync`. |
| `IAutonomousTransactionRunner` | `Abstractions` | Autonomous Coordinator: executes durable `RequireNew` writes surviving outer rollbacks. |
| `ISavepoint` | `Abstractions` | Nested Savepoint Handle: controls partial rollback (`RollbackAsync`) and release (`ReleaseAsync`) within an active transaction. |
| `ITransactionEnlistment` | `Abstractions` | Lifecycle Participant: provides hooks `BeforeCommitAsync`, `AfterCommitAsync`, `AfterRollbackAsync`, `OnExceptionAsync`. |
| `ITransactionLifecycleInterceptor` | `Abstractions` | Session Hook: executes `OnTransactionOpenedAsync` immediately when a physical transaction opens. |
| `IDbConnectionFactory` | `Abstractions` | Abstract Connection Provider: resolves engine-specific `DbConnection` instances asynchronously or synchronously. |
| `IDatabaseDialect` | `Abstractions` | Dialect Specification: encapsulates savepoint syntax and read-only session enforcement. |
| `TransactionOptions` | `Abstractions` | Immutable Configuration: `IsolationLevel`, `Timeout`, `ReadOnly`, `NestedBehavior`, `TransactionName`, `SanitizeTelemetryMetadata`, `OwnsConnection`, `DeferAcquisition`, `CommitOnFailure`. |
| `TransactionState` | `Abstractions` | State Enum: `Created`, `Active`, `Committed`, `RolledBack`, `Failed`, `Disposed`. |
| `NestedTransactionBehavior` | `Abstractions` | Policy Enum: `UseSavepoint`, `JoinExisting`, `RequireNew`, `Suppress`. |
| `TransactionManager` | `Transaction` | Concrete Coordinator: CAS state machine, `AsyncLocal` ambient propagation, and OpenTelemetry instrumentation. |
| `DeferredTransactionUnitOfWork` | `Transaction` | Scoped UoW Coordinator: thread-safe lazy materialization and `CommitOwnedTransactionAsync`. |
| `AutonomousTransactionRunner` | `Transaction` | Concrete Autonomous Runner: enforces `RequireNew` and timeout budgets. |
| `TransactionPipelineBehavior<TRequest, TResponse>` | `Mediator` | Declarative Mediator Behavior: enlists commands matching `ITransactionalCommandOptions`, `IDeferredTransactionalCommand`, and failure commit policies. |
| `DbContextTransactionExtensions` | `EntityFrameworkCore` | EF Core Bridge: materializes deferred context if needed and synchronizes `DbContext` via `UseTransactionAsync`. |
| `PollyTransactionExtensions` | `Resilience` | Resilience Bridge: configures Polly v7/v8 `HandleAmbiguousCommit` predicates. |
| `ConnectionManipulationAnalyzer` | `Analyzers` | Roslyn Diagnostic (`ELT001`): forbids manual lifecycle calls on context-managed `DbConnection` and `DbTransaction`. |

---

## 5. Transaction State Machine & Transitions

The transaction lifecycle is governed by an explicit lock-free CAS state machine (`TransactionStateMachine`) ensuring deterministic, thread-safe transitions:

```mermaid
stateDiagram-v2
    [*] --> Created: "Instantiate Transaction Handle"
    Created --> Active: "BeginAsync()"
    Active --> Active: "CreateSavepointAsync()"
    Active --> Committed: "CommitAsync() succeeds"
    Active --> RolledBack: "RollbackAsync() or DisposeAsync() without commit"
    Active --> Failed: "Commit or Rollback throws before completion"
    Committed --> Disposed: "DisposeAsync()"
    RolledBack --> Disposed: "DisposeAsync()"
    Failed --> Disposed: "DisposeAsync()"
    Disposed --> [*]
```

### State Machine Invariants
1. **At-Most-Once Commit**: Calling `CommitAsync()` on an already committed, rolled-back, or failed transaction throws `TransactionStateException`.
2. **Auto-Rollback on Dispose**: If an active transaction is disposed without an explicit successful commit, `DisposeAsync()` automatically executes a safe rollback.
3. **Commit Failure Ambiguity**: If an exception occurs during physical ADO.NET `CommitAsync()`, state transitions to `Failed` and `TransactionCommitException.IsAmbiguous` is set to `true` if the failure occurred after the commit command was dispatched to the socket. `Committed` is permanent and never transitions to `Failed`.

---

## 6. Ambient Context Flow & Sequence Diagram

`TransactionManager` coordinates transactional execution across asynchronous call stacks via `AsyncLocal`:

```mermaid
sequenceDiagram
    autonumber
    participant App as "Application / Mediator"
    participant TM as "TransactionManager"
    participant Ctx as "ITransactionContext (AsyncLocal)"
    participant Hook as "ITransactionLifecycleInterceptor"
    participant Enlist as "ITransactionEnlistment"
    participant DB as "Relational Database"

    App->>TM: "ExecuteAsync(operation, options)"
    TM->>DB: "Open DbConnection and BeginTransactionAsync()"
    TM->>Ctx: "Create Context and Install AmbientScopeNode"
    TM->>Hook: "OnTransactionOpenedAsync(context)"
    TM->>App: "Invoke operation(context)"
    App->>DB: "Execute Dapper / EF Core Commands"
    App->>Enlist: "Enlist(participant)"
    App-->>TM: "Operation Succeeded"
    TM->>Enlist: "BeforeCommitAsync(context)"
    TM->>DB: "CommitAsync()"
    alt Commit Succeeded
        TM->>Enlist: "AfterCommitAsync(context)"
        TM->>Ctx: "State = Committed"
    else Commit Threw Exception
        TM->>Ctx: "State = Failed"
        TM->>Enlist: "OnExceptionAsync(context, ex)"
    end
    TM->>TM: "Restore Parent AsyncLocal Node"
    TM->>DB: "Dispose Connection if OwnsConnection"
    TM-->>App: "Completed"
```

---

## 7. Nested Transaction Behaviors & Savepoint Semantics

When `ExecuteAsync` or `BeginAsync` is invoked while an ambient transaction is already active, `TransactionManager` evaluates `TransactionOptions.NestedBehavior`:

1. **`UseSavepoint` (Default)**: Creates an internal relational `ISavepoint` (`SavepointTransactionScope`). If the inner scope throws an unhandled exception caught by the outer caller, only the savepoint is rolled back (`ROLLBACK TO SAVEPOINT`), leaving the outer transaction healthy.
2. **`JoinExisting`**: Enlists in the active transaction without creating savepoints (`JoinExistingTransactionScope`). Any failure or disposal without commit calls `SetRollbackOnly` on the parent context.
3. **`RequireNew`**: Suspends the ambient transaction and opens a completely independent physical database connection and transaction (also used by `AutonomousTransactionRunner`).
4. **`Suppress`**: Suspends the ambient transaction context (`SuppressedTransactionScope`), executing inner operations non-transactionally without ambient context pollution. Upon disposal, the outer ambient context is safely restored.

```mermaid
flowchart TD
    subgraph PhysicalTx ["Physical Transaction Boundary (DbTransaction)"]
        Outer["Outer ExecuteAsync(): Insert Order and Charges"]
        subgraph SavepointScope ["Nested Savepoint Scope (ISavepoint)"]
            SP1["Savepoint 'sp_1' Created"]
            Op["Attempt Loyalty Bonus Points Insert"]
            Fail["Points Insert Fails (Conflict)"]
            RollbackSP["ROLLBACK TO SAVEPOINT sp_1"]
        end
        Audit["Fallback: Log Audit and Enlist Outbox"]
        PhysicalCommit["Physical COMMIT: Order Preserved"]
    end

    Outer --> SP1
    SP1 --> Op
    Op --> Fail
    Fail --> RollbackSP
    RollbackSP --> Audit
    Audit --> PhysicalCommit
```

---

## 8. Mediator Pipeline & Declarative Boundaries

With `EricksonLopez.Transaction.Mediator`, transactional boundaries are managed using pipeline behaviors. `TransactionPipelineBehavior<TRequest, TResponse>` inspects `ITransactionalCommandOptions`, `IDeferredTransactionalCommand`, `TransactionPipelineOptions`, `ICommitOnFailureCommand`, and `IConditionalCommitCommand<TResponse>` without reflection.

> **Note:** `[Transactional]` is a **metadata marker** for documentation and tooling purposes (`ADR-032`). It is **not** inspected by the pipeline at runtime.

```mermaid
sequenceDiagram
    autonumber
    participant Client as "API Controller"
    participant Pipe as "Mediator Pipeline"
    participant TxBehavior as "TransactionPipelineBehavior"
    participant TM as "ITransactionManager"
    participant Handler as "CreateOrderCommandHandler"
    participant DB as "Relational Database"

    Client->>Pipe: "Send(CreateOrderCommand)"
    Pipe->>TxBehavior: "Handle(command, next, ct)"
    TxBehavior->>TxBehavior: "Resolve ITransactionalCommandOptions (cast, zero reflection)"
    TxBehavior->>TM: "BeginAsync(options, combinedToken)"
    TM->>DB: "BeginTransactionAsync() (or Defer until first SQL)"
    TxBehavior->>Handler: "next.InvokeAsync()"
    Handler->>DB: "Insert Order and Items"
    Handler-->>TxBehavior: "Result<OrderResponse>.Success"
    TxBehavior->>TM: "CommitAsync(combinedToken)"
    TM->>DB: "CommitAsync()"
    TxBehavior-->>Pipe: "Response"
    Pipe-->>Client: "200 OK"
```

---

## 9. Structural Class Relationships & Error Recovery Decision Tree

```mermaid
classDiagram
    class ITransactionManager {
        +CurrentContext ITransactionContext?
        +BeginAsync(TransactionOptions?, CancellationToken) Task~ITransaction~
        +ExecuteAsync(Func, TransactionOptions?, CancellationToken) Task
    }
    class TransactionManager {
        +CurrentContext ITransactionContext?
        +BeginAsync(TransactionOptions?, CancellationToken) Task~ITransaction~
    }
    class PostgreSqlTransactionManager {
        +CurrentContext ITransactionContext?
        +BeginAsync(TransactionOptions?, CancellationToken) Task~ITransaction~
    }
    class IDeferredTransactionUnitOfWork {
        +HasMaterializedTransaction bool
        +EnsureTransactionAsync(CancellationToken) ValueTask~ITransactionContext~
        +BeginExplicitTransactionAsync(TransactionOptions?, CancellationToken) Task~ITransaction~
    }
    class IAutonomousTransactionRunner {
        +ExecuteAsync(Func, TransactionOptions?, CancellationToken) Task
    }
    class ITransactionContext {
        +TransactionId Guid
        +Connection DbConnection
        +Transaction DbTransaction
        +IsRollbackOnly bool
        +SetRollbackOnly(string) void
    }
    class IDeferredTransactionContext {
        +IsMaterialized bool
        +EnsureMaterializedAsync(CancellationToken) ValueTask
    }

    ITransactionManager <|.. TransactionManager
    ITransactionManager <|.. PostgreSqlTransactionManager
    IDeferredTransactionUnitOfWork <|.. DeferredTransactionUnitOfWork
    IAutonomousTransactionRunner <|.. AutonomousTransactionRunner
    ITransactionContext <|-- IDeferredTransactionContext
```

```mermaid
flowchart TD
    ERR["Exception Occurs During Execution"] --> CHECK_TYPE{"At What Stage Did Failure Occur?"}

    CHECK_TYPE -->|"Inside Operation Delegate"| INNER["Operation Exception"]
    CHECK_TYPE -->|"During CommitAsync()"| COMMIT_FAIL["Commit Exception"]

    INNER --> NESTED_CHECK{"Is Active Scope a Savepoint?"}
    NESTED_CHECK -->|"Yes (UseSavepoint)"| SP_ROLL["Execute ROLLBACK TO SAVEPOINT (Outer Remains Active)"]
    NESTED_CHECK -->|"No (Root or JoinExisting)"| ROOT_ROLL["Execute Full ROLLBACK and AfterRollbackAsync()"]

    COMMIT_FAIL --> AMBIGUOUS_CHECK{"Was Commit Command Dispatched to Socket?"}
    AMBIGUOUS_CHECK -->|"Yes (Network Drop or Timeout)"| MARK_AMBIGUOUS["Throw TransactionCommitException (IsAmbiguous = true)"]
    AMBIGUOUS_CHECK -->|"No (Pre-Dispatch Validation)"| MARK_UNAMBIGUOUS["Throw TransactionCommitException (IsAmbiguous = false)"]

    MARK_AMBIGUOUS --> RECONCILE["Idempotency Reconciliation via HandleAmbiguousCommit()"]
    ROOT_ROLL --> RETRY_CHECK{"Is Exception Transient? (*ErrorClassifier.IsTransient)"}
    RETRY_CHECK -->|"Yes"| RESILIENCE["Outer Resilience Policy Retries Entire Boundary"]
    RETRY_CHECK -->|"No"| RETHROW["Rethrow Exception to Caller"]
```

---

## 10. Non-Functional Invariants & Architectural Rejections

### Core Invariants & Native AOT Boundaries
- **Zero Reflection in Core Engine**: All state transitions, `AsyncLocal` context lookups, and Mediator policy checks execute without unconstrained reflection.
- **Native AOT & Trimming Status (`Partial` Family Aggregate)**: Core, `Abstractions`, `PostgreSql`, `MySql`, `MariaDb`, `Sqlite`, `Result`, `Testing`, `Mediator`, and `Resilience` are **Full Native AOT** (`<IsAotCompatible>true</IsAotCompatible>`, `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>`). Under `EX-AOT-PARTIAL`, `Dapper`, `SqlServer` (`Microsoft.Data.SqlClient`), `Oracle` (`ODP.NET`), and `EntityFrameworkCore` (`Microsoft.EntityFrameworkCore.Relational`) are classified as **Partial AOT** due to upstream driver/ORM reflection paths; `Analyzers` targets `netstandard2.0` (`IsAotCompatible=false`, `NotApplicable`).
- **Low Allocation Footprint**: `TransactionOptions.Default` singleton, `ValueTask` bindings, and `[LoggerMessage]` source-generated logging.
- **Compile-Time Lifecycle Safety**: `ConnectionManipulationAnalyzer` (`ELT001`) rejects manual `DbConnection`/`DbTransaction` mutations on `ITransactionContext` and `IDeferredTransactionContext`.

### Distributed & Transactional Safety Boundaries (`(a)-(e)`)
1. **(a) Preconditions**: Valid non-null `IDbConnectionFactory` / delegate; `TransactionOptions` with valid timeout (`> TimeSpan.Zero` or `null`) and supported `IsolationLevel`; `NestedTransactionBehavior.Suppress` scopes must use parameterless `ExecuteAsync(Func<Task>, ...)` overloads (context-taking overloads throw `InvalidOperationException` when suppressed); single-threaded sequential operations per active `DbConnection`/`DbTransaction` (no `Task.WhenAll` over a shared connection).
2. **(b) Consistency Boundary**: Strict single-database ACID boundary backed by relational engine transactions and `SAVEPOINT` semantics. Cross-database Two-Phase Commit (2PC / MSDTC) is explicitly rejected (`ADR-012`); cross-service workflows must use `EricksonLopez.Outbox` + `EricksonLopez.Idempotency` (within-store transactional atomicity vs at-least-once network dispatch).
3. **(c) Failure Model**: Domain/validation failures returned via `EricksonLopez.Result` (`ExecuteResultAsync`, `TransactionPipelineBehavior`) automatically roll back without throwing exceptions unless `ICommitOnFailureCommand` / `CommitOnFailure = true` is explicitly opted in; physical/driver failures throw typed exceptions (`TransactionCommitException`, `TransactionTimeoutException`, `TransactionStateException`).
4. **(d) Temporal & Scope Semantics**: Outer transaction deadlines (`TransactionOptions.Timeout`) propagate via linked `CancellationTokenSource`; nested `UseSavepoint` rolls back only the inner savepoint while leaving the outer transaction intact; `JoinExisting` shares the outer transaction and marks `SetRollbackOnly` on failure; `RequireNew` and `AutonomousTransactionRunner` open isolated physical connections surviving outer rollbacks.
5. **(e) Safety & Liveness Guarantees**: Lock-free CAS `TransactionStateMachine` prevents double-commit/double-rollback (`TransactionStateException`); `DisposeAsync()` guarantees auto-rollback of uncommitted scopes; when a socket drops after `COMMIT` dispatch (`TransactionCommitException.IsAmbiguous == true`), the library never performs blind automatic retries (`ADR-004`/`ADR-011`) and delegates idempotent reconciliation to the caller (`PollyTransactionExtensions.HandleAmbiguousCommit` / Outbox verification).

### Systematic Architectural Rejections
1. **Rejection of Distributed 2PC (MSDTC)**: Distributed two-phase commit introduces severe availability bottlenecks and blocking locks. Distributed consistency must be achieved via Sagas and the Transactional Outbox pattern ([ADR-012](decisions/index.md)).
2. **Rejection of Internal Query Retries**: Retrying individual SQL statements inside an aborted transaction block is invalid (e.g., PostgreSQL `25P02`). Retries must wrap the entire transaction boundary from the Application layer ([ADR-011](decisions/index.md)).
3. **Rejection of ORM Change Tracking in Coordinator**: `EricksonLopez.Transaction` controls the *transaction boundary*, leaving object-relational mapping and query generation to dedicated libraries (Dapper, ADO.NET, EF Core) ([ADR-023](decisions/index.md)).
