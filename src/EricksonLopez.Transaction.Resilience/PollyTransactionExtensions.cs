// Copyright © Erickson Lopez. MIT License.
using System;
using EricksonLopez.Transaction.Exceptions;
using Polly;

namespace EricksonLopez.Transaction.Resilience;

/// <summary>
/// Provides Polly resilience extensions specifically designed for the transaction ecosystem.
/// </summary>
/// <remarks>
/// <para>
/// Idempotency Requirement: An ambiguous commit (<see cref="TransactionCommitException.IsAmbiguous"/> == <see langword="true"/>)
/// indicates that the <c>COMMIT</c> command was already dispatched to the database engine before the network transport or client failed.
/// The underlying database transaction may have already durably committed.
/// </para>
/// <para>
/// Never attach blind retry policies to ambiguous commits unless the retried operation is strictly idempotent
/// (e.g., guarded by a persisted idempotency key or reconciliation check).
/// </para>
/// </remarks>
public static class PollyTransactionExtensions
{
    /// <summary>
    /// Configures a <see cref="PolicyBuilder"/> to handle ambiguous transaction commit outcomes.
    /// </summary>
    /// <param name="policyBuilder">The base policy builder to configure.</param>
    /// <returns>The configured <see cref="PolicyBuilder"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="policyBuilder"/> is <see langword="null"/>.</exception>
    public static PolicyBuilder HandleAmbiguousCommit(this PolicyBuilder policyBuilder)
    {
        ArgumentNullException.ThrowIfNull(policyBuilder);

        return policyBuilder.Or<TransactionCommitException>(static ex => ex.IsAmbiguous);
    }

    /// <summary>
    /// Creates a base policy builder that triggers on ambiguous transaction commit outcomes.
    /// </summary>
    /// <returns>A <see cref="PolicyBuilder"/> configured to handle ambiguous transaction commits.</returns>
    public static PolicyBuilder HandleAmbiguousCommit()
    {
        return Policy.Handle<TransactionCommitException>(static ex => ex.IsAmbiguous);
    }

    /// <summary>
    /// Configures a Polly v8 <see cref="PredicateBuilder"/> to handle ambiguous transaction commit outcomes.
    /// </summary>
    /// <param name="predicateBuilder">The Polly v8 predicate builder to configure.</param>
    /// <returns>The configured <see cref="PredicateBuilder{TResult}"/> instance for untyped resilience pipelines.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="predicateBuilder"/> is <see langword="null"/>.</exception>
    public static PredicateBuilder<object> HandleAmbiguousCommit(this PredicateBuilder predicateBuilder)
    {
        ArgumentNullException.ThrowIfNull(predicateBuilder);

        return predicateBuilder.Handle<TransactionCommitException>(static ex => ex.IsAmbiguous);
    }

    /// <summary>
    /// Configures a typed Polly v8 <see cref="PredicateBuilder{TResult}"/> to handle ambiguous transaction commit outcomes.
    /// </summary>
    /// <typeparam name="TResult">The result type handled by the resilience strategy.</typeparam>
    /// <param name="predicateBuilder">The Polly v8 typed predicate builder to configure.</param>
    /// <returns>The configured <see cref="PredicateBuilder{TResult}"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="predicateBuilder"/> is <see langword="null"/>.</exception>
    public static PredicateBuilder<TResult> HandleAmbiguousCommit<TResult>(this PredicateBuilder<TResult> predicateBuilder)
    {
        ArgumentNullException.ThrowIfNull(predicateBuilder);

        return predicateBuilder.Handle<TransactionCommitException>(static ex => ex.IsAmbiguous);
    }
}
