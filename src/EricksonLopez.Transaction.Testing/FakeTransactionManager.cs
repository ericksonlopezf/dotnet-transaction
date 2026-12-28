// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction.Exceptions;

namespace EricksonLopez.Transaction.Testing;

/// <summary>
/// Provides an in-memory test double of <see cref="ITransactionManager"/> for unit and integration testing.
/// </summary>
/// <remarks>
/// All transactions created by this manager are tracked in <see cref="StartedTransactions"/>,
/// enabling assertions on transaction lifecycle behavior.
/// The <see cref="ExceptionToThrowOnCommit"/> property can be used to simulate commit failures.
/// </remarks>
public sealed class FakeTransactionManager : ITransactionManager
{
    private sealed class FakeAmbientNode
    {
        public FakeAmbientNode? Parent { get; }
        public ITransactionContext? Context { get; set; }
        public bool IsSuppressed { get; init; }
        public bool IsDisposed { get; set; }

        public FakeAmbientNode(FakeAmbientNode? parent)
        {
            Parent = parent;
        }
    }

    private readonly List<FakeTransaction> _startedTransactions = new();
    private readonly AsyncLocal<FakeAmbientNode?> _ambientStack = new();
    private readonly Lock _lock = new();

    /// <summary>
    /// Gets the read-only collection of transactions created by this manager.
    /// </summary>
    public IReadOnlyList<FakeTransaction> StartedTransactions
    {
        get
        {
            lock (_lock)
            {
                return _startedTransactions.ToArray();
            }
        }
    }

    /// <summary>
    /// Gets or sets an optional exception to throw during commit across created transactions.
    /// </summary>
    public Exception? ExceptionToThrowOnCommit { get; set; }

    /// <summary>
    /// Gets or sets the ambient transaction context active on the current asynchronous flow.
    /// </summary>
    /// <remarks>The setter is available to allow tests to pre-configure or inspect ambient state.</remarks>
    public ITransactionContext? CurrentContext
    {
        get
        {
            FakeAmbientNode? node = _ambientStack.Value;
            while (node is not null && node.IsDisposed)
            {
                node = node.Parent;
            }

            if (node is null || node.IsSuppressed)
            {
                return null;
            }

            return node.Context;
        }
        set
        {
            if (value is null)
            {
                _ambientStack.Value = null;
            }
            else
            {
                _ambientStack.Value = new FakeAmbientNode(_ambientStack.Value)
                {
                    Context = value
                };
            }
        }
    }

    /// <inheritdoc/>
    public Task<ITransaction> BeginAsync(TransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        bool isSuppressed = options?.NestedBehavior == NestedTransactionBehavior.Suppress;

        var context = new FakeTransactionContext(isolationLevel: options?.IsolationLevel ?? TransactionIsolationLevel.ReadCommitted)
        {
            CancellationToken = cancellationToken
        };

        var scopeNode = new FakeAmbientNode(_ambientStack.Value)
        {
            Context = context,
            IsSuppressed = isSuppressed
        };

        var tx = new FakeTransaction(
            context,
            onDisposed: () =>
            {
                scopeNode.IsDisposed = true;
                scopeNode.Context = null;
            },
            isSuppressed: isSuppressed)
        {
            ExceptionToThrowOnCommit = ExceptionToThrowOnCommit
        };

        lock (_lock)
        {
            _startedTransactions.Add(tx);
        }

        _ambientStack.Value = scopeNode;
        return Task.FromResult<ITransaction>(tx);
    }

    /// <inheritdoc/>
    public Task ExecuteAsync(
        Func<ITransactionContext, Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            async tx =>
            {
                await operation(tx.Context).ConfigureAwait(false);
                return default(ValueTuple);
            },
            options,
            rejectSuppress: true,
            suppressHint: "ExecuteAsync(Func<Task>)",
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task ExecuteAsync(
        Func<Task> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            async _ =>
            {
                await operation().ConfigureAwait(false);
                return default(ValueTuple);
            },
            options,
            rejectSuppress: false,
            suppressHint: null,
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task<TResult> ExecuteAsync<TResult>(
        Func<ITransactionContext, Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            tx => operation(tx.Context),
            options,
            rejectSuppress: true,
            suppressHint: "ExecuteAsync(Func<Task<TResult>>)",
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task<TResult> ExecuteAsync<TResult>(
        Func<Task<TResult>> operation,
        TransactionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteCoreAsync(
            _ => operation(),
            options,
            rejectSuppress: false,
            suppressHint: null,
            cancellationToken);
    }

    private async Task<TResult> ExecuteCoreAsync<TResult>(
        Func<ITransaction, Task<TResult>> invokeOperation,
        TransactionOptions? options,
        bool rejectSuppress,
        string? suppressHint,
        CancellationToken cancellationToken)
    {
        if (rejectSuppress && options?.NestedBehavior == NestedTransactionBehavior.Suppress)
        {
            throw new InvalidOperationException(
                $"Cannot pass an ITransactionContext operation to a suppressed transaction scope. Use {suppressHint} instead.");
        }

        using CancellationTokenSource? timeoutCts = options?.Timeout.HasValue == true
            ? new CancellationTokenSource(options.Timeout.Value)
            : null;
        using CancellationTokenSource? linkedCts = timeoutCts is not null && cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;

        CancellationToken combinedToken = linkedCts?.Token ?? timeoutCts?.Token ?? cancellationToken;

        try
        {
            ITransaction tx = await BeginAsync(options, combinedToken).ConfigureAwait(false);
            await using (tx.ConfigureAwait(false))
            {
                TResult result = await invokeOperation(tx).ConfigureAwait(false);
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
