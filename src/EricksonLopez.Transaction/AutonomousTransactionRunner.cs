// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction.Exceptions;

namespace EricksonLopez.Transaction;

/// <summary>
/// Default implementation of <see cref="IAutonomousTransactionRunner"/> that executes critical operations
/// inside an independent physical connection and transaction (<see cref="NestedTransactionBehavior.RequireNew"/>),
/// ensuring durable commits even when an outer ambient transaction rolls back.
/// </summary>
public sealed class AutonomousTransactionRunner : IAutonomousTransactionRunner
{
    private readonly ITransactionManager _transactionManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="AutonomousTransactionRunner"/> class.
    /// </summary>
    /// <param name="transactionManager">The underlying transaction coordinator.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transactionManager"/> is <see langword="null"/>.</exception>
    public AutonomousTransactionRunner(ITransactionManager transactionManager)
    {
        _transactionManager = transactionManager ?? throw new ArgumentNullException(nameof(transactionManager));
    }

    /// <inheritdoc />
    public Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            async (_, ct) =>
            {
                await operation(ct).ConfigureAwait(false);
                return default(ValueTuple);
            },
            options,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task ExecuteAsync(
        Func<ITransactionContext, CancellationToken, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            async (tx, ct) =>
            {
                await operation(tx.Context, ct).ConfigureAwait(false);
                return default(ValueTuple);
            },
            options,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync((_, ct) => operation(ct), options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<TResult> ExecuteAsync<TResult>(
        Func<ITransactionContext, CancellationToken, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync((tx, ct) => operation(tx.Context, ct), options, cancellationToken);
    }

    private async Task<TResult> ExecuteCoreAsync<TResult>(
        Func<ITransaction, CancellationToken, Task<TResult>> invokeOperation,
        TransactionOptions? options,
        CancellationToken cancellationToken)
    {
        TimeSpan? configuredTimeout = options?.Timeout;
        ValidateTimeout(options);
        TransactionOptions beginOptions = NormalizeAutonomousOptions(options);

        using CancellationTokenSource? timeoutCts = configuredTimeout.HasValue
            ? new CancellationTokenSource(configuredTimeout.Value)
            : null;
        using CancellationTokenSource? linkedCts = timeoutCts is not null && cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;

        CancellationToken combinedToken = linkedCts?.Token ?? timeoutCts?.Token ?? cancellationToken;

        try
        {
            ITransaction transaction = await _transactionManager
                .BeginAsync(beginOptions, combinedToken)
                .ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                TResult result = await invokeOperation(transaction, combinedToken).ConfigureAwait(false);
                combinedToken.ThrowIfCancellationRequested();
                await transaction.CommitAsync(combinedToken).ConfigureAwait(false);
                return result;
            }
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            throw new TransactionTimeoutException(configuredTimeout!.Value);
        }
    }

    private static TransactionOptions NormalizeAutonomousOptions(TransactionOptions? options)
    {
        if (options is null)
        {
            return TransactionOptions.Autonomous;
        }

        return options with
        {
            NestedBehavior = NestedTransactionBehavior.RequireNew,
            OwnsConnection = true,
            DeferAcquisition = false,
            Timeout = null
        };
    }

    private static void ValidateTimeout(TransactionOptions? options)
    {
        if (options?.Timeout.HasValue == true &&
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
