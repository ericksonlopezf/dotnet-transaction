// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction;

/// <summary>
/// Defines a contract for executing critical durability operations (such as authentication lockout counters, security audit entries,
/// and compromised token-family revocations) on an independent autonomous database connection and transaction
/// whose commit survives even if an enclosing ambient transaction rolls back.
/// </summary>
public interface IAutonomousTransactionRunner
{
    /// <summary>
    /// Executes the specified asynchronous action inside an independent autonomous transaction and commits it durably.
    /// </summary>
    /// <param name="operation">The asynchronous operation to execute within the autonomous transaction scope.</param>
    /// <param name="options">Optional transaction configuration overrides (nested behavior is always forced to <see cref="NestedTransactionBehavior.RequireNew"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the specified asynchronous action receiving the autonomous <see cref="ITransactionContext"/> and commits it durably.
    /// </summary>
    /// <param name="operation">The asynchronous operation receiving the autonomous transaction context.</param>
    /// <param name="options">Optional transaction configuration overrides (nested behavior is always forced to <see cref="NestedTransactionBehavior.RequireNew"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task ExecuteAsync(
        Func<ITransactionContext, CancellationToken, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the specified asynchronous function inside an independent autonomous transaction, commits it durably, and returns its result.
    /// </summary>
    /// <typeparam name="TResult">The type of result returned by the operation.</typeparam>
    /// <param name="operation">The asynchronous operation to execute within the autonomous transaction scope.</param>
    /// <param name="options">Optional transaction configuration overrides (nested behavior is always forced to <see cref="NestedTransactionBehavior.RequireNew"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation and containing the computed result.</returns>
    Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the specified asynchronous function receiving the autonomous <see cref="ITransactionContext"/>, commits it durably, and returns its result.
    /// </summary>
    /// <typeparam name="TResult">The type of result returned by the operation.</typeparam>
    /// <param name="operation">The asynchronous operation receiving the autonomous transaction context.</param>
    /// <param name="options">Optional transaction configuration overrides (nested behavior is always forced to <see cref="NestedTransactionBehavior.RequireNew"/>).</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation and containing the computed result.</returns>
    Task<TResult> ExecuteAsync<TResult>(
        Func<ITransactionContext, CancellationToken, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default);
}
