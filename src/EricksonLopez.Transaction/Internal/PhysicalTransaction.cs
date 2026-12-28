// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data.Common;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Transaction.Diagnostics;
using EricksonLopez.Transaction.Exceptions;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Represents the physical implementation of <see cref="ITransaction"/> managing underlying ADO.NET connection and transaction lifecycles.
/// </summary>
internal sealed class PhysicalTransaction : ITransaction
{
    private readonly IInternalTransactionContext _context;
    private readonly TransactionStateMachine _stateMachine;
    private readonly bool _ownsConnection;
    private readonly bool _sanitizeTelemetryMetadata;
    private readonly long _startTimestamp;
    private readonly Activity? _activity;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private const string OutcomeTag = "transaction.outcome";
    private int _disposed;

    public PhysicalTransaction(
        TransactionContext context,
        TransactionStateMachine stateMachine,
        DbConnection connection,
        DbTransaction transaction,
        bool ownsConnection,
        string? transactionName = null,
        bool sanitizeTelemetryMetadata = false)
        : this(
            context ?? throw new ArgumentNullException(nameof(context)),
            stateMachine ?? throw new ArgumentNullException(nameof(stateMachine)),
            ownsConnection,
            transactionName,
            sanitizeTelemetryMetadata)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
    }

    internal PhysicalTransaction(
        IInternalTransactionContext context,
        TransactionStateMachine stateMachine,
        bool ownsConnection,
        string? transactionName = null,
        bool sanitizeTelemetryMetadata = false)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _stateMachine = stateMachine ?? throw new ArgumentNullException(nameof(stateMachine));
        _ownsConnection = ownsConnection;
        _sanitizeTelemetryMetadata = sanitizeTelemetryMetadata;
        _startTimestamp = Stopwatch.GetTimestamp();

        _activity = TransactionDiagnostics.StartActivity(
            "Transaction.Execute",
            _context.TransactionId,
            _context.IsolationLevel,
            transactionName,
            sanitizeTelemetryMetadata);

        TransactionDiagnostics.RecordStarted(_context.IsolationLevel);
    }

    /// <inheritdoc/>
    public Guid TransactionId => _context.TransactionId;

    /// <inheritdoc/>
    public ITransactionContext Context => _context;

    /// <inheritdoc/>
    public TransactionState State => _stateMachine.CurrentState;

    internal int GateCurrentCount => _gate.CurrentCount;

    /// <inheritdoc/>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        (CancellationToken combinedToken, CancellationTokenSource? linkedCts) = CancellationTokenMerger.Merge(_context.CancellationToken, cancellationToken);
        using (linkedCts)
        {
            try
            {
                await _gate.WaitAsync(combinedToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (await _gate.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
                {
                    try
                    {
                        if (Volatile.Read(ref _disposed) == 0)
                        {
                            _stateMachine.TransitionToFailed();
                        }
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }

                throw;
            }

            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

                if (_context.IsRollbackOnly)
                {
                    await RollbackInternalAsync(combinedToken).ConfigureAwait(false);
                    throw CreateRollbackOnlyCommitException();
                }

                if (_stateMachine.CurrentState != TransactionState.Active)
                {
                    throw new TransactionStateException(_stateMachine.CurrentState, "Commit");
                }

                bool commitDispatched = false;

                try
                {
                    await _context.ExecuteBeforeCommitHooksAsync(combinedToken).ConfigureAwait(false);

                    if (_context.IsRollbackOnly)
                    {
                        await RollbackInternalAsync(combinedToken).ConfigureAwait(false);
                        throw CreateRollbackOnlyCommitException();
                    }

                    combinedToken.ThrowIfCancellationRequested();

                    DbTransaction? activeTx = _context.ActiveTransaction;
                    if (activeTx is not null)
                    {
                        commitDispatched = true;
                        await activeTx.CommitAsync(combinedToken).ConfigureAwait(false);
                    }

                    _stateMachine.TransitionToCommitted();

                    double elapsedMs = Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
                    TransactionDiagnostics.RecordCommitted(_context.IsolationLevel, elapsedMs);
                    _activity?.SetTag(OutcomeTag, "committed");
                    _activity?.SetStatus(ActivityStatusCode.Ok);
                }
                catch (TransactionStateException)
                {
                    throw;
                }
                catch (TransactionCommitException) when (!commitDispatched)
                {
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    _stateMachine.TransitionToFailed();
                    if (commitDispatched)
                    {
                        RecordFailureDiagnostics(ex);
                        await _context.ExecuteOnExceptionHooksAsync(ex, CancellationToken.None).ConfigureAwait(false);

                        throw new TransactionCommitException(
                            $"Failed to commit transaction '{TransactionId}'. The operation was canceled after the commit was dispatched to the database engine. The final database state is indeterminate.",
                            ex,
                            isAmbiguous: true);
                    }

                    throw;
                }
                catch (Exception ex)
                {
                    _stateMachine.TransitionToFailed();
                    RecordFailureDiagnostics(ex);
                    await _context.ExecuteOnExceptionHooksAsync(ex, CancellationToken.None).ConfigureAwait(false);

                    throw new TransactionCommitException(
                        $"Failed to commit transaction '{TransactionId}'. The final database state may be indeterminate.",
                        ex,
                        isAmbiguous: commitDispatched);
                }

                try
                {
                    await _context.ExecuteAfterCommitHooksAsync(combinedToken).ConfigureAwait(false);
                }
                catch (Exception hookEx)
                {
                    SetActivityErrorStatus(hookEx.Message);
                    await _context.ExecuteOnExceptionHooksAsync(hookEx, CancellationToken.None).ConfigureAwait(false);

                    throw new TransactionPostCommitException(
                        $"The database transaction '{TransactionId}' was committed successfully, but one or more post-commit hooks failed.",
                        hookEx);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <inheritdoc/>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        if (_stateMachine.CurrentState is TransactionState.RolledBack or TransactionState.Disposed)
        {
            return;
        }

        (CancellationToken combinedToken, CancellationTokenSource? linkedCts) = CancellationTokenMerger.Merge(_context.CancellationToken, cancellationToken);
        using (linkedCts)
        {
            await _gate.WaitAsync(combinedToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
                await RollbackInternalAsync(combinedToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private async Task RollbackInternalAsync(CancellationToken combinedToken)
    {
        if (_stateMachine.CurrentState is TransactionState.RolledBack or TransactionState.Disposed)
        {
            return;
        }

        if (_stateMachine.CurrentState == TransactionState.Committed)
        {
            throw new TransactionStateException(TransactionState.Committed, "Rollback");
        }

        try
        {
            DbTransaction? activeTx = _context.ActiveTransaction;
            if (activeTx is not null)
            {
                await activeTx.RollbackAsync(combinedToken).ConfigureAwait(false);
            }

            _stateMachine.TransitionToRolledBack();

            double elapsedMs = Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
            TransactionDiagnostics.RecordRolledBack(_context.IsolationLevel, elapsedMs);
            _activity?.SetTag(OutcomeTag, "rolled_back");

            await _context.ExecuteAfterRollbackHooksAsync(combinedToken).ConfigureAwait(false);
        }
        catch (TransactionStateException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _stateMachine.TransitionToFailed();
            throw;
        }
        catch (Exception ex)
        {
            _stateMachine.TransitionToFailed();
            await _context.ExecuteOnExceptionHooksAsync(ex, CancellationToken.None).ConfigureAwait(false);
            throw new TransactionRollbackException($"Failed to rollback transaction '{TransactionId}'.", ex);
        }
    }

    /// <inheritdoc/>
    public async Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        (CancellationToken combinedToken, CancellationTokenSource? linkedCts) = CancellationTokenMerger.Merge(_context.CancellationToken, cancellationToken);
        using (linkedCts)
        {
            await _gate.WaitAsync(combinedToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

                if (_stateMachine.CurrentState != TransactionState.Active)
                {
                    throw new TransactionStateException(_stateMachine.CurrentState, "CreateSavepoint");
                }

                return await _context.CreateSavepointAsync(name, combinedToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            DbConnection? activeConnection = _context.ActiveConnection;
            DbTransaction? activeTransaction = _context.ActiveTransaction;

            TransactionState currentState = _stateMachine.CurrentState;
            if (currentState is TransactionState.Active or TransactionState.Failed or TransactionState.Created)
            {
                try
                {
                    if (activeTransaction is not null)
                    {
                        await activeTransaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }

                    _stateMachine.TransitionToRolledBack();

                    double elapsedMs = Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
                    TransactionDiagnostics.RecordRolledBack(_context.IsolationLevel, elapsedMs);
                    _activity?.SetTag(OutcomeTag, "rolled_back");

                    await _context.ExecuteAfterRollbackHooksAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _stateMachine.TransitionToFailed();
                    RecordFailureDiagnostics(ex);
                    await _context.ExecuteOnExceptionHooksAsync(ex, CancellationToken.None).ConfigureAwait(false);

                    if (!_ownsConnection)
                    {
                        try
                        {
                            await activeConnection!.CloseAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                            // Suppress secondary failure when closing contaminated pooled connection
                        }
                    }
                }
            }

            if (activeTransaction is not null)
            {
                try
                {
                    await activeTransaction.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Ignore transaction disposal failures
                }
            }

            if (_ownsConnection && activeConnection is not null)
            {
                try
                {
                    await activeConnection.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Ignore connection disposal failures
                }
            }

            await _context.DisposeAsync().ConfigureAwait(false);
            _stateMachine.TransitionToDisposed();
            _activity?.Dispose();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void RecordFailureDiagnostics(Exception ex)
    {
        double elapsedMs = Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
        TransactionDiagnostics.RecordFailed(_context.IsolationLevel, elapsedMs, ex.GetType().Name);
        _activity?.SetTag(OutcomeTag, "failed");
        SetActivityErrorStatus(ex.Message);
    }

    private void SetActivityErrorStatus(string message) =>
        _activity?.SetStatus(ActivityStatusCode.Error, _sanitizeTelemetryMetadata ? "[REDACTED]" : message);

    private TransactionCommitException CreateRollbackOnlyCommitException()
    {
        string? reason = _context.RollbackOnlyReason;
        string suffix = string.IsNullOrWhiteSpace(reason) ? string.Empty : $" Reason: {reason}";
        return new TransactionCommitException(
            $"Transaction '{TransactionId}' cannot be committed because it was marked rollback-only by an inner scope.{suffix}");
    }
}
