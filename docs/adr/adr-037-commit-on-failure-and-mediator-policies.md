# ADR-037: Commit-on-Failure and Declarative Mediator Pipeline Policies

- **Status:** Accepted
- **Date:** 2026-12-13
- **Authors:** Erickson Lopez (`ericksonlopezf@gmail.com`)

## Context

By default (`ADR-006`, `ADR-024`), functional failure outcomes (`IResultOutcome.IsFailure == true`) trigger automatic transaction rollback. Certain domain commands, however, persist domain state transitions (such as recording a soft payment decline or incrementing a rate-limit counter inside the primary aggregate) while returning a functional failure `Result` to the caller, or require opt-out from automatic transaction opening.

## Decision

We introduce reflection-free, 100% Native AOT-compatible marker interfaces in `EricksonLopez.Transaction.Mediator` alongside `TransactionOptions.CommitOnFailure`:

1. `INonTransactionalCommand` and `INonAutoTransactionalCommand`: Exclude requests from automatic `TransactionPipelineBehavior` wrapping so handlers can coordinate manual boundaries via `IDeferredTransactionUnitOfWork.BeginExplicitTransactionAsync`.
2. `IDeferredTransactionalCommand` and `TransactionPipelineOptions.DeferAcquisitionByDefault`: Enable lazy connection acquisition declaratively.
3. `ICommitOnFailureCommand`, `IConditionalCommitCommand<TResponse>`, and `TransactionOptions.CommitOnFailure`: Allow controlled commit on functional failure responses.
4. **Absolute Precedence of `IsRollbackOnly` (`INV-03`)**: If any participant or nested `JoinExisting` scope called `context.SetRollbackOnly(reason)`, rollback ALWAYS prevails over `CommitOnFailure`, `ICommitOnFailureCommand`, and `IConditionalCommitCommand<TResponse>`.

## Consequences

- Preserves zero-reflection Native AOT safety (`ADR-010`, `ADR-032`) while supporting complex enterprise CQRS workflows without sacrificing rollback-only safety invariants.
