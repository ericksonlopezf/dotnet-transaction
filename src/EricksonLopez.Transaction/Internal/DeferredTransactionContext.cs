// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Represents a lazy <see cref="IDeferredTransactionContext"/> that defers physical <see cref="DbConnection"/>
/// checkout, <c>BEGIN TRANSACTION</c>, and <see cref="ITransactionLifecycleInterceptor"/> execution until first SQL access.
/// </summary>
internal sealed class DeferredTransactionContext : IDeferredTransactionContext, IInternalTransactionContext
{
    private readonly List<ITransactionEnlistment> _enlistments = new();
    private readonly TransactionOptions _options;
    private readonly TransactionStateMachine _stateMachine;
    private readonly IDbConnectionFactory _connectionFactory;
    private readonly IEnumerable<IDatabaseDialect>? _dialects;
    private readonly IEnumerable<ITransactionLifecycleInterceptor>? _lifecycleInterceptors;
    private readonly SemaphoreSlim _materializationGate = new(1, 1);
    private readonly AsyncLocal<bool> _isMaterializingCurrentFlow = new();
    private readonly Lock _lock = new();
    private DbConnection? _connection;
    private DbTransaction? _transaction;
    private IDatabaseDialect? _dialect;
    private volatile int _materializationState; // 0 = deferred, 1 = materializing (re-entrant safe), 2 = materialized
    private int _disposed;
    private volatile bool _isRollbackOnly;
    private string? _rollbackOnlyReason;

    public DeferredTransactionContext(
        Guid transactionId,
        TransactionOptions options,
        TransactionStateMachine stateMachine,
        IDbConnectionFactory connectionFactory,
        IEnumerable<IDatabaseDialect>? dialects,
        IEnumerable<ITransactionLifecycleInterceptor>? lifecycleInterceptors,
        CancellationToken cancellationToken)
    {
        TransactionId = transactionId;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _stateMachine = stateMachine ?? throw new ArgumentNullException(nameof(stateMachine));
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _dialects = dialects;
        _lifecycleInterceptors = lifecycleInterceptors;
        IsolationLevel = options.IsolationLevel;
        CancellationToken = cancellationToken;
    }

    private bool IsAccessibleInCurrentFlow =>
        _materializationState == 2 || (_materializationState == 1 && _isMaterializingCurrentFlow.Value);

    /// <inheritdoc />
    public Guid TransactionId { get; }

    /// <inheritdoc />
    public bool IsMaterialized => IsAccessibleInCurrentFlow;

    /// <inheritdoc />
    public DbConnection? ActiveConnection => IsAccessibleInCurrentFlow ? _connection : null;

    /// <inheritdoc />
    public DbTransaction? ActiveTransaction => IsAccessibleInCurrentFlow ? _transaction : null;

    /// <inheritdoc />
    public DbConnection Connection
    {
        get
        {
            EnsureMaterializedSynchronously();
            return _connection!;
        }
    }

    /// <inheritdoc />
    public DbTransaction Transaction
    {
        get
        {
            EnsureMaterializedSynchronously();
            return _transaction!;
        }
    }

    /// <inheritdoc />
    public TransactionState State => _stateMachine.CurrentState;

    /// <inheritdoc />
    public TransactionIsolationLevel IsolationLevel { get; }

    /// <inheritdoc />
    public CancellationToken CancellationToken { get; }

    /// <inheritdoc />
    public IReadOnlyList<ITransactionEnlistment> Enlistments
    {
        get
        {
            lock (_lock)
            {
                return _enlistments.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public bool IsRollbackOnly => _isRollbackOnly;

    public string? RollbackOnlyReason => Volatile.Read(ref _rollbackOnlyReason);

    /// <inheritdoc />
    public void SetRollbackOnly(string reason)
    {
        Interlocked.CompareExchange(ref _rollbackOnlyReason, reason ?? string.Empty, null);
        _isRollbackOnly = true;
    }

    /// <inheritdoc />
    public ValueTask EnsureMaterializedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (IsAccessibleInCurrentFlow)
        {
            return ValueTask.CompletedTask;
        }

        return MaterializeSlowAsync(cancellationToken);
    }

    private void EnsureMaterializedSynchronously()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (IsAccessibleInCurrentFlow)
        {
            return;
        }

        if (SynchronizationContext.Current is null)
        {
            MaterializeSlowAsync(CancellationToken).AsTask().GetAwaiter().GetResult();
        }
        else
        {
            Task.Run(() => MaterializeSlowAsync(CancellationToken).AsTask()).GetAwaiter().GetResult();
        }
    }

    private async ValueTask MaterializeSlowAsync(CancellationToken cancellationToken)
    {
        (CancellationToken combinedToken, CancellationTokenSource? linkedCts) = CancellationTokenMerger.Merge(CancellationToken, cancellationToken);
        using (linkedCts)
        {
            await _materializationGate.WaitAsync(combinedToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
                if (_materializationState == 2)
                {
                    return;
                }

                (DbConnection connection, DbTransaction dbTx, IDatabaseDialect dialect) =
                    await PhysicalTransactionHelper.AcquireAndBeginAsync(_connectionFactory, _options, _dialects, combinedToken).ConfigureAwait(false);

                try
                {
                    _connection = connection;
                    _transaction = dbTx;
                    _dialect = dialect;
                    _isMaterializingCurrentFlow.Value = true;
                    _materializationState = 1;

                    try
                    {
                        if (_lifecycleInterceptors is not null)
                        {
                            foreach (ITransactionLifecycleInterceptor interceptor in _lifecycleInterceptors)
                            {
                                await interceptor.OnTransactionOpenedAsync(this, combinedToken).ConfigureAwait(false);
                            }
                        }
                    }
                    finally
                    {
                        _isMaterializingCurrentFlow.Value = false;
                    }

                    _materializationState = 2;
                }
                catch
                {
                    _materializationState = 0;
                    _connection = null;
                    _transaction = null;
                    _dialect = null;

                    await PhysicalTransactionHelper.CleanupFailedInitializationAsync(connection, dbTx, _options.OwnsConnection).ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                _materializationGate.Release();
            }
        }
    }

    /// <inheritdoc />
    public async Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        Savepoint.ValidateName(name);

        await EnsureMaterializedAsync(cancellationToken).ConfigureAwait(false);
        return await PhysicalTransactionHelper.CreateSavepointCoreAsync(
            _connection!,
            _transaction!,
            _dialect!,
            name,
            CancellationToken,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Enlist(ITransactionEnlistment enlistment)
    {
        ArgumentNullException.ThrowIfNull(enlistment);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        lock (_lock)
        {
            _enlistments.Add(enlistment);
        }
    }

    public Task ExecuteBeforeCommitHooksAsync(CancellationToken cancellationToken) =>
        PhysicalTransactionHelper.ExecuteBeforeCommitHooksAsync(this, Enlistments, cancellationToken);

    public Task ExecuteAfterCommitHooksAsync(CancellationToken cancellationToken) =>
        PhysicalTransactionHelper.ExecuteAfterCommitHooksAsync(this, Enlistments, cancellationToken);

    public Task ExecuteAfterRollbackHooksAsync(CancellationToken cancellationToken) =>
        PhysicalTransactionHelper.ExecuteAfterRollbackHooksAsync(this, Enlistments, cancellationToken);

    public Task ExecuteOnExceptionHooksAsync(Exception exception, CancellationToken cancellationToken) =>
        PhysicalTransactionHelper.ExecuteOnExceptionHooksAsync(this, Enlistments, exception, cancellationToken);

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        return ValueTask.CompletedTask;
    }
}
