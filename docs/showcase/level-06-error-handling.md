# Level 06: Error Handling, Commit Ambiguity & Error Classifiers

> **Level:** 06 | **Category:** Resilience | **Executable Reference:** [`Level6_ErrorHandling.cs`](../../samples/Showcase/Levels/Level6_ErrorHandling.cs)

---

## 1. Exception Hierarchy

`EricksonLopez.Transaction` defines a specialized, strongly typed exception hierarchy under [`EricksonLopez.Transaction.Exceptions`](../../src/EricksonLopez.Transaction.Abstractions/Exceptions/):

```text
Exception
└── TransactionException (Base — catches all library-managed faults)
    ├── TransactionCommitException       (Physical commit failed; IsAmbiguous flag for network uncertainty)
    ├── TransactionPostCommitException   (DB committed durably but post-commit hook threw — do NOT rollback)
    ├── TransactionRollbackException     (Teardown rollback failed due to connection drop)
    ├── TransactionStateException        (Illegal lifecycle state transition — ActualState, AttemptedOperation)
    └── TransactionTimeoutException      (Execution exceeded TransactionOptions.Timeout — Timeout property)
```

---

## 2. Commit Ambiguity Handling (`IsAmbiguous`)

When `CommitAsync` fails due to a network drop, TCP timeout, or proxy reset, the database engine may have already written the transaction to disk. Treating this failure as a guaranteed rollback results in **duplicate charges and split-brain corruption**.

```csharp
try
{
    await txManager.ExecuteAsync(async context =>
    {
        await idempotencyStore.RecordKeyAsync(requestId, context);
        await paymentService.ChargeCardAsync(details, context);
    }, TransactionOptions.Default, ct);
}
catch (TransactionCommitException ex) when (ex.IsAmbiguous)
{
    // The transaction MAY have succeeded on the database.
    // Query Idempotency Store or target entity to verify state before retrying:
    bool committed = await idempotencyStore.HasKeyAsync(requestId);
    if (!committed)
    {
        throw; // Safe to retry outer operation
    }
}
```

---

## 3. Multi-Dialect Error Classifiers for Outer Resilience

Outer resilience policies (e.g. Polly) use the 6 dialect error classifiers to identify transient deadlock and serialization failures:

| Engine | Error Classifier | Deadlock Detection | Serialization Conflict | Additional Predicates |
|---|---|---|---|---|
| **PostgreSQL** | `PostgreSqlErrorClassifier` | `IsDeadlock` (`40P01`) | `IsSerializationFailure` (`40001`) | `IsInFailedTransaction` (`25P02`), `IsTransient` |
| **SQL Server** | `SqlServerErrorClassifier` | `IsDeadlock` (`1205`) | `IsSerializationFailure` (`3960`, `3961`) | `IsTransient` (incl. `1222` lock timeout) |
| **MySQL** | `MySqlErrorClassifier` | `IsDeadlock` (`1213`) | *(None; `IsLockWaitTimeout` `1205`)* | `IsTransient` |
| **MariaDB** | `MariaDbErrorClassifier` | `IsDeadlock` (`1213`) | *(None; `IsLockWaitTimeout` `1205`)* | `IsTransient` |
| **Oracle** | `OracleErrorClassifier` | `IsDeadlock` (`ORA-00060`) | `IsSerializationFailure` (`ORA-08177`) | `IsTransient` (incl. `ORA-30006`) |
| **SQLite** | `SqliteErrorClassifier` | *(None; `IsBusyOrLocked` `5`/`6`)* | *(None)* | `IsTransient` |
