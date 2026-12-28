// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using EricksonLopez.Transaction.Exceptions;
using ResultInstance = EricksonLopez.Result.Result;

namespace EricksonLopez.Transaction.Result;

/// <summary>
/// Provides functional extension methods for <see cref="ITransactionManager"/> integrating with the <see cref="ResultInstance"/> type.
/// </summary>
public static class TransactionResultExtensions
{
    /// <summary>
    /// Executes a contextual asynchronous operation returning a <see cref="ResultInstance"/> within an automatic transaction boundary, committing on success and rolling back on failure.
    /// </summary>
    /// <param name="manager">The transaction manager.</param>
    /// <param name="operation">The asynchronous operation returning a <see cref="ResultInstance"/>.</param>
    /// <param name="options">The transaction options controlling isolation level, timeout, and nesting behavior, or <see langword="null"/> to use defaults.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the resulting <see cref="ResultInstance"/> produced by the operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="manager"/> or <paramref name="operation"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="options"/> specifies a non-positive <see cref="TransactionOptions.Timeout"/> other than <see cref="Timeout.InfiniteTimeSpan"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="options"/> specifies <see cref="NestedTransactionBehavior.Suppress"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled before or during execution.</exception>
    /// <exception cref="TransactionTimeoutException">The configured <see cref="TransactionOptions.Timeout"/> expires before the transaction completes.</exception>
    public static Task<ResultInstance> ExecuteResultAsync(
        this ITransactionManager manager,
        Func<ITransactionContext, Task<ResultInstance>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(operation);

        return ExecuteCoreAsync(
            manager,
            tx => operation(tx.Context),
            options,
            rejectSuppress: true,
            suppressHint: "ExecuteResultAsync(Func<Task<Result>>)",
            cancellationToken);
    }

    /// <summary>
    /// Executes a contextual asynchronous operation returning a value-typed <see cref="Result{TValue}"/> within an automatic transaction boundary, committing on success and rolling back on failure.
    /// </summary>
    /// <typeparam name="TValue">The type of the value contained in a successful result.</typeparam>
    /// <param name="manager">The transaction manager.</param>
    /// <param name="operation">The asynchronous operation returning a <see cref="Result{TValue}"/>.</param>
    /// <param name="options">The transaction options controlling isolation level, timeout, and nesting behavior, or <see langword="null"/> to use defaults.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the resulting <see cref="Result{TValue}"/> produced by the operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="manager"/> or <paramref name="operation"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="options"/> specifies a non-positive <see cref="TransactionOptions.Timeout"/> other than <see cref="Timeout.InfiniteTimeSpan"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="options"/> specifies <see cref="NestedTransactionBehavior.Suppress"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled before or during execution.</exception>
    /// <exception cref="TransactionTimeoutException">The configured <see cref="TransactionOptions.Timeout"/> expires before the transaction completes.</exception>
    public static Task<Result<TValue>> ExecuteResultAsync<TValue>(
        this ITransactionManager manager,
        Func<ITransactionContext, Task<Result<TValue>>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(operation);

        return ExecuteCoreAsync(
            manager,
            tx => operation(tx.Context),
            options,
            rejectSuppress: true,
            suppressHint: "ExecuteResultAsync(Func<Task<Result<TValue>>>)",
            cancellationToken);
    }

    /// <summary>
    /// Executes a parameterless asynchronous operation returning a <see cref="ResultInstance"/> within an automatic transaction boundary, committing on success and rolling back on failure.
    /// </summary>
    /// <param name="manager">The transaction manager.</param>
    /// <param name="operation">The asynchronous operation returning a <see cref="ResultInstance"/>.</param>
    /// <param name="options">The transaction options controlling isolation level, timeout, and nesting behavior, or <see langword="null"/> to use defaults.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the resulting <see cref="ResultInstance"/> produced by the operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="manager"/> or <paramref name="operation"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="options"/> specifies a non-positive <see cref="TransactionOptions.Timeout"/> other than <see cref="Timeout.InfiniteTimeSpan"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled before or during execution.</exception>
    /// <exception cref="TransactionTimeoutException">The configured <see cref="TransactionOptions.Timeout"/> expires before the transaction completes.</exception>
    public static Task<ResultInstance> ExecuteResultAsync(
        this ITransactionManager manager,
        Func<Task<ResultInstance>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(operation);

        return ExecuteCoreAsync(
            manager,
            _ => operation(),
            options,
            rejectSuppress: false,
            suppressHint: string.Empty,
            cancellationToken);
    }

    /// <summary>
    /// Executes a parameterless asynchronous operation returning a value-typed <see cref="Result{TValue}"/> within an automatic transaction boundary, committing on success and rolling back on failure.
    /// </summary>
    /// <typeparam name="TValue">The type of the value contained in a successful result.</typeparam>
    /// <param name="manager">The transaction manager.</param>
    /// <param name="operation">The asynchronous operation returning a <see cref="Result{TValue}"/>.</param>
    /// <param name="options">The transaction options controlling isolation level, timeout, and nesting behavior, or <see langword="null"/> to use defaults.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task representing the asynchronous operation. The task result contains the resulting <see cref="Result{TValue}"/> produced by the operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="manager"/> or <paramref name="operation"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="options"/> specifies a non-positive <see cref="TransactionOptions.Timeout"/> other than <see cref="Timeout.InfiniteTimeSpan"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled before or during execution.</exception>
    /// <exception cref="TransactionTimeoutException">The configured <see cref="TransactionOptions.Timeout"/> expires before the transaction completes.</exception>
    public static Task<Result<TValue>> ExecuteResultAsync<TValue>(
        this ITransactionManager manager,
        Func<Task<Result<TValue>>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(operation);

        return ExecuteCoreAsync(
            manager,
            _ => operation(),
            options,
            rejectSuppress: false,
            suppressHint: string.Empty,
            cancellationToken);
    }

    private static async Task<TOutcome> ExecuteCoreAsync<TOutcome>(
        ITransactionManager manager,
        Func<ITransaction, Task<TOutcome>> invokeOperation,
        TransactionOptions? options,
        bool rejectSuppress,
        string suppressHint,
        CancellationToken cancellationToken)
        where TOutcome : IResultOutcome
    {
        TransactionOptions effectiveOptions = options ?? TransactionOptions.Default;
        ValidateTimeout(effectiveOptions);

        bool isSuppressed = effectiveOptions.NestedBehavior == NestedTransactionBehavior.Suppress;
        if (rejectSuppress && isSuppressed)
        {
            throw new InvalidOperationException(
                $"Cannot pass an ITransactionContext operation to a suppressed transaction scope. Use {suppressHint} instead.");
        }

        using CancellationTokenSource? timeoutCts = effectiveOptions.Timeout.HasValue
            ? new CancellationTokenSource(effectiveOptions.Timeout.Value)
            : null;

        using CancellationTokenSource? linkedCts = timeoutCts is not null && cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;

        CancellationToken combinedToken = linkedCts?.Token ?? timeoutCts?.Token ?? cancellationToken;

        try
        {
            ITransaction transaction = await manager.BeginAsync(effectiveOptions, combinedToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                TOutcome outcome = await invokeOperation(transaction).ConfigureAwait(false);
                bool canCommitOnFailure = effectiveOptions.CommitOnFailure && (isSuppressed || !transaction.Context.IsRollbackOnly);

                if (outcome.IsSuccess || canCommitOnFailure)
                {
                    combinedToken.ThrowIfCancellationRequested();
                    await transaction.CommitAsync(combinedToken).ConfigureAwait(false);
                }
                else
                {
                    await transaction.RollbackAsync(combinedToken).ConfigureAwait(false);
                }

                return outcome;
            }
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            throw new TransactionTimeoutException(effectiveOptions.Timeout!.Value);
        }
    }

    private static void ValidateTimeout(TransactionOptions options)
    {
        if (options.Timeout.HasValue &&
            options.Timeout.Value <= TimeSpan.Zero &&
            options.Timeout.Value != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.Timeout.Value,
                "TransactionOptions.Timeout must be greater than TimeSpan.Zero.");
        }
    }
}
