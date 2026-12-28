// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction.Exceptions;

namespace EricksonLopez.Transaction.Testing;

/// <summary>
/// Provides an in-memory test double for <see cref="IAutonomousTransactionRunner"/> that records every autonomous
/// transaction execution independently of any outer <see cref="FakeTransactionManager"/> rollback.
/// </summary>
public sealed class FakeAutonomousTransactionRunner : IAutonomousTransactionRunner
{
    private readonly List<FakeTransaction> _autonomousTransactions = new();
    private readonly FakeTransactionManager? _transactionManager;
    private readonly Lock _lock = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="FakeAutonomousTransactionRunner"/> class.
    /// </summary>
    /// <param name="transactionManager">Optional <see cref="FakeTransactionManager"/> whose ambient context is temporarily switched during autonomous execution and restored upon exit.</param>
    public FakeAutonomousTransactionRunner(FakeTransactionManager? transactionManager = null)
    {
        _transactionManager = transactionManager;
    }

    /// <summary>
    /// Gets the read-only list of autonomous transactions executed through this runner.
    /// </summary>
    public IReadOnlyList<FakeTransaction> AutonomousTransactions
    {
        get
        {
            lock (_lock)
            {
                return _autonomousTransactions.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteAsync((_, ct) => operation(ct), options, cancellationToken);
    }

    /// <inheritdoc />
    public Task ExecuteAsync(
        Func<ITransactionContext, CancellationToken, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteAsync(
            async (ctx, ct) =>
            {
                await operation(ctx, ct).ConfigureAwait(false);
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
        return ExecuteAsync((_, ct) => operation(ct), options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<TResult> ExecuteAsync<TResult>(
        Func<ITransactionContext, CancellationToken, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        using CancellationTokenSource? timeoutCts = options?.Timeout.HasValue == true
            ? new CancellationTokenSource(options.Timeout.Value)
            : null;
        using CancellationTokenSource? linkedCts = timeoutCts is not null && cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;

        CancellationToken combinedToken = linkedCts?.Token ?? timeoutCts?.Token ?? cancellationToken;

        ITransactionContext? previousContext = _transactionManager?.CurrentContext;
        var context = new FakeTransactionContext(isolationLevel: options?.IsolationLevel ?? TransactionIsolationLevel.ReadCommitted)
        {
            CancellationToken = combinedToken
        };

        var tx = new FakeTransaction(
            context,
            _transactionManager is null ? null : () => _transactionManager.CurrentContext = previousContext);

        try
        {
            await using (tx.ConfigureAwait(false))
            {
                lock (_lock)
                {
                    _autonomousTransactions.Add(tx);
                }

                if (_transactionManager is not null)
                {
                    _transactionManager.CurrentContext = context;
                }

                TResult result = await operation(context, combinedToken).ConfigureAwait(false);
                combinedToken.ThrowIfCancellationRequested();
                await tx.CommitAsync(combinedToken).ConfigureAwait(false);
                return result;
            }
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            throw new TransactionTimeoutException(options!.Timeout!.Value);
        }
    }
}
