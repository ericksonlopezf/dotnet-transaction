# ADR-035: Autonomous Transaction Runner

- **Status:** Accepted
- **Date:** 2026-12-13
- **Authors:** Erickson Lopez (`ericksonlopezf@gmail.com`)

## Context

Security auditing, failed-login lockout counters, token-theft revocation, and compliance logging require durable persistence even when the enclosing business transaction aborts due to validation failure, unauthorized access, or unhandled exceptions.

## Decision

We provide `IAutonomousTransactionRunner` (`AutonomousTransactionRunner` in `EricksonLopez.Transaction` and `FakeAutonomousTransactionRunner` in `EricksonLopez.Transaction.Testing`):

1. **Mandatory Physical Isolation**: `AutonomousTransactionRunner` normalizes options to force `NestedBehavior = NestedTransactionBehavior.RequireNew`, `OwnsConnection = true`, and `DeferAcquisition = false`, checking out a dedicated physical connection and committing independently of any ambient transaction.
2. **Timeout Parity**: Configured `TransactionOptions.Timeout` durations are enforced via linked `CancellationTokenSource` timers and translated deterministically to `TransactionTimeoutException`.
3. **Ambient Restoration**: Upon completion or failure of the autonomous scope, `ITransactionManager.CurrentContext` restores the outer ambient context untouched.

## Consequences

- Security and compliance records survive outer transaction rollbacks deterministically.
- Because an active outer materialized transaction and an inner autonomous transaction hold two simultaneous connections from the pool, connection pools must be sized with `MaxPoolSize > MaxConcurrentAutonomousWorkflows * 2` (or paired with `DeferAcquisition = true` on outer workflows).
