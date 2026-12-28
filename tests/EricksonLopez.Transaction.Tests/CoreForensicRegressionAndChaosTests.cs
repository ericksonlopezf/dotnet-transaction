// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Transaction.Diagnostics;
using EricksonLopez.Transaction.Dialects;
using EricksonLopez.Transaction.Exceptions;
using EricksonLopez.Transaction.Internal;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace EricksonLopez.Transaction.Tests;

public sealed class CoreForensicRegressionAndChaosTests
{
    private sealed class CustomSyncContext : SynchronizationContext
    {
        public int PostCount;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref PostCount);
            ThreadPool.QueueUserWorkItem(_ => d(state));
        }
    }

    private sealed class HookEnlistment : ITransactionEnlistment
    {
        public Func<ITransactionContext, CancellationToken, Task>? OnBeforeCommit { get; init; }
        public Func<ITransactionContext, CancellationToken, Task>? OnAfterCommit { get; init; }
        public Func<ITransactionContext, CancellationToken, Task>? OnAfterRollback { get; init; }
        public Func<ITransactionContext, Exception, CancellationToken, Task>? OnError { get; init; }

        public Task BeforeCommitAsync(ITransactionContext context, CancellationToken cancellationToken = default) =>
            OnBeforeCommit?.Invoke(context, cancellationToken) ?? Task.CompletedTask;

        public Task AfterCommitAsync(ITransactionContext context, CancellationToken cancellationToken = default) =>
            OnAfterCommit?.Invoke(context, cancellationToken) ?? Task.CompletedTask;

        public Task AfterRollbackAsync(ITransactionContext context, CancellationToken cancellationToken = default) =>
            OnAfterRollback?.Invoke(context, cancellationToken) ?? Task.CompletedTask;

        public Task OnExceptionAsync(ITransactionContext context, Exception exception, CancellationToken cancellationToken = default) =>
            OnError?.Invoke(context, exception, cancellationToken) ?? Task.CompletedTask;
    }

    private sealed class FaultInjectingConnection : DbConnection
    {
        private ConnectionState _state;
        public readonly List<string> ExecutedCommands = new();
        public int CloseCalls;
        public int DisposeCalls;
        public Exception? OpenException { get; set; }
        public Exception? BeginTxException { get; set; }
        public Exception? CloseException { get; set; }
        public Exception? CommandException { get; set; }
        public FaultInjectingTransaction? LastTransaction { get; private set; }
        public Func<FaultInjectingConnection, FaultInjectingTransaction>? TransactionFactory { get; set; }

        public FaultInjectingConnection(ConnectionState initialState = ConnectionState.Closed)
        {
            _state = initialState;
        }

        [AllowNull]
        public override string ConnectionString { get; set; } = "FaultInjecting";
        public override string Database => "FaultDb";
        public override string DataSource => "FaultMemory";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => _state;

        public override void ChangeDatabase(string databaseName)
        {
        }

        public override void Close()
        {
            Interlocked.Increment(ref CloseCalls);
            if (CloseException is not null)
            {
                throw CloseException;
            }

            _state = ConnectionState.Closed;
        }

        public override Task CloseAsync()
        {
            Close();
            return Task.CompletedTask;
        }

        public override void Open()
        {
            if (OpenException is not null)
            {
                throw OpenException;
            }

            _state = ConnectionState.Open;
        }

        public override Task OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Open();
            return Task.CompletedTask;
        }

        protected override DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel)
        {
            if (BeginTxException is not null)
            {
                throw BeginTxException;
            }

            LastTransaction = TransactionFactory?.Invoke(this) ?? new FaultInjectingTransaction(this, isolationLevel);
            return LastTransaction;
        }

        protected override ValueTask<DbTransaction> BeginDbTransactionAsync(System.Data.IsolationLevel isolationLevel, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(BeginDbTransaction(isolationLevel));
        }

        protected override DbCommand CreateDbCommand() => new FaultInjectingCommand(this);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Increment(ref DisposeCalls);
                _state = ConnectionState.Closed;
            }

            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            return base.DisposeAsync();
        }
    }

    private sealed class FaultInjectingTransaction : DbTransaction
    {
        private readonly FaultInjectingConnection _connection;
        private readonly System.Data.IsolationLevel _isolationLevel;
        public int CommitCalls;
        public int RollbackCalls;
        public int DisposeCalls;
        public Exception? CommitException { get; set; }
        public Func<CancellationToken, Task>? OnCommitAsync { get; set; }
        public Exception? RollbackException { get; set; }
        public Exception? DisposeException { get; set; }
        public Exception? SavepointRollbackException { get; set; }
        public bool ThrowNotSupportedOnNativeSavepoint { get; set; } = true;

        public FaultInjectingTransaction(FaultInjectingConnection connection, System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.ReadCommitted)
        {
            _connection = connection;
            _isolationLevel = isolationLevel;
        }

        protected override DbConnection DbConnection => _connection;
        public override System.Data.IsolationLevel IsolationLevel => _isolationLevel;

        public override void Commit()
        {
            Interlocked.Increment(ref CommitCalls);
            if (CommitException is not null)
            {
                throw CommitException;
            }
        }

        public override async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref CommitCalls);
            if (OnCommitAsync is not null)
            {
                await OnCommitAsync(cancellationToken);
            }

            if (CommitException is not null)
            {
                throw CommitException;
            }
        }

        public override void Rollback()
        {
            Interlocked.Increment(ref RollbackCalls);
            if (RollbackException is not null)
            {
                throw RollbackException;
            }
        }

        public override Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref RollbackCalls);
            if (RollbackException is not null)
            {
                throw RollbackException;
            }

            return Task.CompletedTask;
        }

        public override Task SaveAsync(string savepointName, CancellationToken cancellationToken = default)
        {
            if (ThrowNotSupportedOnNativeSavepoint)
            {
                throw new NotSupportedException();
            }

            _connection.ExecutedCommands.Add($"NATIVE_SAVE:{savepointName}");
            return Task.CompletedTask;
        }

        public override Task RollbackAsync(string savepointName, CancellationToken cancellationToken = default)
        {
            if (SavepointRollbackException is not null)
            {
                throw SavepointRollbackException;
            }

            if (ThrowNotSupportedOnNativeSavepoint)
            {
                throw new NotSupportedException();
            }

            _connection.ExecutedCommands.Add($"NATIVE_ROLLBACK:{savepointName}");
            return Task.CompletedTask;
        }

        public override Task ReleaseAsync(string savepointName, CancellationToken cancellationToken = default)
        {
            if (ThrowNotSupportedOnNativeSavepoint)
            {
                throw new NotSupportedException();
            }

            _connection.ExecutedCommands.Add($"NATIVE_RELEASE:{savepointName}");
            return Task.CompletedTask;
        }

        public override async ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref DisposeCalls);
            await base.DisposeAsync();
            if (DisposeException is not null)
            {
                throw DisposeException;
            }
        }
    }

    private sealed class FaultInjectingCommand : DbCommand
    {
        private readonly FaultInjectingConnection _connection;

        public FaultInjectingCommand(FaultInjectingConnection connection)
        {
            _connection = connection;
        }

        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get => _connection; set { } }
        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel()
        {
        }

        public override int ExecuteNonQuery()
        {
            if (_connection.CommandException is not null)
            {
                throw _connection.CommandException;
            }

            _connection.ExecutedCommands.Add(CommandText);
            return 1;
        }

        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(ExecuteNonQuery());
        }

        public override object? ExecuteScalar() => 1;
        public override void Prepare()
        {
        }

        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
    }

    private sealed class SimulatedMySqlDialect : IDatabaseDialect, IPreBeginTransactionDialect
    {
        public bool CanHandle(DbConnection connection) => connection is FaultInjectingConnection { ConnectionString: "MySqlSim" };

        public Task ApplyPreBeginReadOnlyModeAsync(DbConnection connection, CancellationToken cancellationToken = default)
        {
            using DbCommand cmd = connection.CreateCommand();
            cmd.CommandText = "PRE_BEGIN_SET_READ_ONLY;";
            return cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        public Task ApplyReadOnlyModeAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public string GetSavepointCreationSql(string savepointName) => $"SAVEPOINT {savepointName};";
        public string GetSavepointRollbackSql(string savepointName) => $"ROLLBACK TO SAVEPOINT {savepointName};";
        public string? GetSavepointReleaseSql(string savepointName) => $"RELEASE SAVEPOINT {savepointName};";
    }

    private sealed class SimulatedSqlServerDialect : IDatabaseDialect
    {
        public bool CanHandle(DbConnection connection) => connection is FaultInjectingConnection { ConnectionString: "SqlServerSim" };
        public Task ApplyReadOnlyModeAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public string GetSavepointCreationSql(string savepointName) => $"SAVE TRANSACTION {savepointName};";
        public string GetSavepointRollbackSql(string savepointName) => $"ROLLBACK TRANSACTION {savepointName};";
        public string? GetSavepointReleaseSql(string savepointName) => null;
    }

    [Fact]
    public async Task TransactionStateMachine_ConcurrentCasContention_ShouldAllowExactlyOneWinnerBetweenCommitAndRollback()
    {
        for (int i = 0; i < 64; i++)
        {
            var sm = new TransactionStateMachine(TransactionState.Active);
            using var barrier = new Barrier(2);

            int committedWins = 0;
            int rolledBackWins = 0;
            int stateExceptions = 0;

            Task t1 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                try
                {
                    sm.TransitionToCommitted();
                    Interlocked.Increment(ref committedWins);
                }
                catch (TransactionStateException)
                {
                    Interlocked.Increment(ref stateExceptions);
                }
            });

            Task t2 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                try
                {
                    sm.TransitionToRolledBack();
                    Interlocked.Increment(ref rolledBackWins);
                }
                catch (TransactionStateException)
                {
                    Interlocked.Increment(ref stateExceptions);
                }
            });

            await Task.WhenAll(t1, t2);

            (committedWins + rolledBackWins).Should().Be(1);
            stateExceptions.Should().Be(1);
        }

        var committedSm = new TransactionStateMachine(TransactionState.Active);
        committedSm.TransitionToCommitted();
        committedSm.TransitionToFailed();
        committedSm.CurrentState.Should().Be(TransactionState.Committed);

        var disposedSm = new TransactionStateMachine(TransactionState.Active);
        disposedSm.TransitionToDisposed();
        disposedSm.TransitionToRolledBack();
        disposedSm.CurrentState.Should().Be(TransactionState.Disposed);
        Assert.Throws<TransactionStateException>(() => disposedSm.TransitionToCommitted());
    }

    [Fact]
    public async Task OutsideGateCancellation_OnPhysicalAndDeferredTransactions_ShouldNotCorruptInFlightCommit()
    {
        foreach (bool defer in new[] { false, true })
        {
            var gateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var manager = new TransactionManager(new DelegateDbConnectionFactory(_ =>
                ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))));

            await using ITransaction tx = await manager.BeginAsync(new TransactionOptions { DeferAcquisition = defer });
            if (defer)
            {
                await ((IDeferredTransactionContext)tx.Context).EnsureMaterializedAsync();
            }

            tx.Context.Enlist(new HookEnlistment
            {
                OnBeforeCommit = async (_, _) =>
                {
                    gateEntered.TrySetResult();
                    await releaseCommit.Task;
                }
            });

            Task inFlightCommit = tx.CommitAsync();
            await gateEntered.Task;

            using var waiterCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tx.CommitAsync(waiterCts.Token));

            releaseCommit.TrySetResult();
            await inFlightCommit;
            tx.State.Should().Be(TransactionState.Committed);
        }
    }

    [Fact]
    public async Task DeferredPhysicalTransaction_FullLifecycleParity_PostCommitAmbiguousRollbackOnlyAndEmergencyClose()
    {
        var activities = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == TransactionDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => activities.Add(a)
        };
        ActivitySource.AddActivityListener(listener);

        // 1. Unmaterialized commit, rollback, and auto-rollback dispose -> 0 connections checked out
        int checkouts = 0;
        var zeroManager = new TransactionManager(new DelegateDbConnectionFactory(_ =>
        {
            Interlocked.Increment(ref checkouts);
            return ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open));
        }));

        await using (ITransaction unmatCommit = await zeroManager.BeginAsync(TransactionOptions.Deferred))
        {
            await unmatCommit.CommitAsync();
            unmatCommit.State.Should().Be(TransactionState.Committed);
            await Assert.ThrowsAsync<TransactionStateException>(() => unmatCommit.CommitAsync());
            await Assert.ThrowsAsync<TransactionStateException>(() => unmatCommit.RollbackAsync());
            await Assert.ThrowsAsync<TransactionStateException>(() => unmatCommit.CreateSavepointAsync("sp"));
        }

        await using (ITransaction unmatRb = await zeroManager.BeginAsync(TransactionOptions.Deferred))
        {
            await unmatRb.RollbackAsync();
            await unmatRb.RollbackAsync();
            unmatRb.State.Should().Be(TransactionState.RolledBack);
        }

        await using (ITransaction unmatDispose = await zeroManager.BeginAsync(TransactionOptions.Deferred))
        {
            unmatDispose.State.Should().Be(TransactionState.Active);
        }

        checkouts.Should().Be(0);

        // 2. Materialized Inside BeforeCommitAsync -> Physical Commit + AfterCommit failure -> TransactionPostCommitException + Redacted status
        var matConn = new FaultInjectingConnection(ConnectionState.Open);
        var matManager = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(matConn)));

        await using (ITransaction tx = await matManager.BeginAsync(new TransactionOptions
        {
            DeferAcquisition = true,
            SanitizeTelemetryMetadata = true,
            TransactionName = "SecretPiiTx"
        }))
        {
            tx.Context.Enlist(new HookEnlistment
            {
                OnBeforeCommit = async (ctx, ct) =>
                {
                    await ((IDeferredTransactionContext)ctx).EnsureMaterializedAsync(ct);
                },
                OnAfterCommit = (_, _) => throw new InvalidOperationException("Sensitive post-commit message")
            });

            await Assert.ThrowsAsync<TransactionPostCommitException>(() => tx.CommitAsync());
            tx.State.Should().Be(TransactionState.Committed);
            matConn.LastTransaction!.CommitCalls.Should().Be(1);
        }

        activities.Should().Contain(a => a.Status == ActivityStatusCode.Error && a.StatusDescription == "[REDACTED]");

        // 3. BeforeCommit sets SetRollbackOnly -> rolls back and throws non-ambiguous TransactionCommitException with reason
        var vetoConn = new FaultInjectingConnection(ConnectionState.Open);
        var vetoManager = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(vetoConn)));
        await using (ITransaction tx = await vetoManager.BeginAsync(TransactionOptions.Deferred))
        {
            await ((IDeferredTransactionContext)tx.Context).EnsureMaterializedAsync();
            tx.Context.Enlist(new HookEnlistment
            {
                OnBeforeCommit = (ctx, _) =>
                {
                    ctx.SetRollbackOnly("compliance-veto");
                    return Task.CompletedTask;
                }
            });

            TransactionCommitException vetoEx = await Assert.ThrowsAsync<TransactionCommitException>(() => tx.CommitAsync());
            vetoEx.IsAmbiguous.Should().BeFalse();
            vetoEx.Message.Should().Contain("compliance-veto");
            tx.State.Should().Be(TransactionState.RolledBack);
            vetoConn.LastTransaction!.RollbackCalls.Should().Be(1);
        }

        // 4. Ambiguous commit + OwnsConnection=false emergency CloseAsync on failed rollback during DisposeAsync
        var borrowedConn = new FaultInjectingConnection(ConnectionState.Open)
        {
            TransactionFactory = c => new FaultInjectingTransaction(c)
            {
                CommitException = new TimeoutException("TCP drop post-dispatch"),
                RollbackException = new InvalidOperationException("Broken pipe during rollback"),
                DisposeException = new InvalidOperationException("Dispose error swallowed")
            },
            CloseException = new InvalidOperationException("Close error swallowed")
        };

        var borrowedManager = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(borrowedConn)));
        ITransaction borrowedTx = await borrowedManager.BeginAsync(new TransactionOptions
        {
            DeferAcquisition = true,
            OwnsConnection = false,
            SanitizeTelemetryMetadata = true
        });

        await ((IDeferredTransactionContext)borrowedTx.Context).EnsureMaterializedAsync();
        TransactionCommitException ambEx = await Assert.ThrowsAsync<TransactionCommitException>(() => borrowedTx.CommitAsync());
        ambEx.IsAmbiguous.Should().BeTrue();
        borrowedTx.State.Should().Be(TransactionState.Failed);

        await borrowedTx.DisposeAsync();
        await borrowedTx.DisposeAsync();
        borrowedConn.CloseCalls.Should().BeGreaterThanOrEqualTo(1);
        borrowedConn.DisposeCalls.Should().Be(0);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => borrowedTx.CommitAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => borrowedTx.RollbackAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => borrowedTx.CreateSavepointAsync("sp"));

        // 5. Additional DeferredPhysicalTransaction branches: pre-SetRollbackOnly(empty), post-dispatch cancel, pre-dispatch cancel, RollbackException, and unredacted status
        using (var cancelOnCommitCts = new CancellationTokenSource())
        {
            var cancelPostDispatchConn = new FaultInjectingConnection(ConnectionState.Open)
            {
                TransactionFactory = c => new FaultInjectingTransaction(c)
                {
                    OnCommitAsync = ct =>
                    {
                        cancelOnCommitCts.Cancel();
                        ct.ThrowIfCancellationRequested();
                        return Task.CompletedTask;
                    }
                }
            };
            var postCancelMgr = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(cancelPostDispatchConn)));
            await using ITransaction postCancelTx = await postCancelMgr.BeginAsync(TransactionOptions.Deferred);
            await ((IDeferredTransactionContext)postCancelTx.Context).EnsureMaterializedAsync();
            TransactionCommitException postCancelEx = await Assert.ThrowsAsync<TransactionCommitException>(() => postCancelTx.CommitAsync(cancelOnCommitCts.Token));
            postCancelEx.IsAmbiguous.Should().BeTrue();
        }

        using (var preCancelCts = new CancellationTokenSource())
        {
            var preCancelMgr = new TransactionManager(new DelegateDbConnectionFactory(_ =>
                ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))));
            await using (ITransaction preCancelTx = await preCancelMgr.BeginAsync(TransactionOptions.Deferred))
            {
                preCancelTx.Context.Enlist(new HookEnlistment
                {
                    OnBeforeCommit = (_, _) =>
                    {
                        preCancelCts.Cancel();
                        return Task.CompletedTask;
                    }
                });
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preCancelTx.CommitAsync(preCancelCts.Token));
            }

            await using (ITransaction preRbOnlyTx = await preCancelMgr.BeginAsync(TransactionOptions.Deferred))
            {
                preRbOnlyTx.Context.SetRollbackOnly(string.Empty);
                await Assert.ThrowsAsync<TransactionCommitException>(() => preRbOnlyTx.CommitAsync());
            }
        }

        var rbFailConn = new FaultInjectingConnection(ConnectionState.Open)
        {
            TransactionFactory = c => new FaultInjectingTransaction(c)
            {
                RollbackException = new InvalidOperationException("explicit deferred rollback fault")
            }
        };
        var rbFailMgr = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(rbFailConn)));
        await using (ITransaction rbFailTx = await rbFailMgr.BeginAsync(TransactionOptions.Deferred))
        {
            await ((IDeferredTransactionContext)rbFailTx.Context).EnsureMaterializedAsync();
            ISavepoint dsp = await rbFailTx.CreateSavepointAsync("dsp1");
            await dsp.ReleaseAsync();
            await Assert.ThrowsAsync<TransactionRollbackException>(() => rbFailTx.RollbackAsync());
        }
    }

    [Fact]
    public async Task DeferredTransactionContext_FailureTeardownSyncContextBrokenStateAndConcurrentInterceptors_ShouldRemainLeakFree()
    {
        // 1. Null returned by factory
        var nullManager = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(null!)));
        await using (ITransaction tx = await nullManager.BeginAsync(TransactionOptions.Deferred))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => ((IDeferredTransactionContext)tx.Context).EnsureMaterializedAsync().AsTask());
        }

        // 2. Second interceptor fails + dbTx.DisposeAsync throws -> connection disposed and primary exception preserved
        var failingConn = new FaultInjectingConnection(ConnectionState.Broken)
        {
            TransactionFactory = c => new FaultInjectingTransaction(c)
            {
                DisposeException = new InvalidOperationException("secondary tx dispose fault")
            }
        };

        var interceptor1 = new ActionInterceptor(_ => Task.CompletedTask);
        var interceptor2 = new ActionInterceptor(_ => throw new InvalidOperationException("RLS tenant missing"));
        var failManager = new TransactionManager(
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(failingConn)),
            logger: null,
            dialects: null,
            lifecycleInterceptors: new ITransactionLifecycleInterceptor[] { interceptor1, interceptor2 });

        await using (ITransaction tx = await failManager.BeginAsync(TransactionOptions.Deferred))
        {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ((IDeferredTransactionContext)tx.Context).EnsureMaterializedAsync().AsTask());
            ex.Message.Should().Contain("RLS tenant missing");
            failingConn.CloseCalls.Should().Be(1);
            failingConn.DisposeCalls.Should().Be(1);
        }

        // 3. EnsureMaterializedSynchronously under custom SynchronizationContext + concurrent thread gated until interceptor completes
        var interceptorStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowInterceptorFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool rlsConfigured = false;

        var gatingInterceptor = new ActionInterceptor(async ctx =>
        {
            _ = ctx.Connection;
            _ = ctx.Transaction;
            ISavepoint sp = await ctx.CreateSavepointAsync("sp_reentrant");
            await sp.ReleaseAsync();

            interceptorStarted.TrySetResult();
            await allowInterceptorFinish.Task;
            Volatile.Write(ref rlsConfigured, true);
        });

        var gatedManager = new TransactionManager(
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Closed))),
            logger: null,
            dialects: null,
            lifecycleInterceptors: new[] { gatingInterceptor });

        await using (ITransaction tx = await gatedManager.BeginAsync(TransactionOptions.Deferred))
        {
            Task materializer = ((IDeferredTransactionContext)tx.Context).EnsureMaterializedAsync().AsTask();
            await interceptorStarted.Task;

            Task<bool> concurrentReaderSawRls = Task.Run(() =>
            {
                _ = tx.Context.Connection;
                return Volatile.Read(ref rlsConfigured);
            });

            await Task.Delay(25);
            concurrentReaderSawRls.IsCompleted.Should().BeFalse();

            allowInterceptorFinish.TrySetResult();
            await materializer;
            (await concurrentReaderSawRls).Should().BeTrue();
        }

        SynchronizationContext? previousSync = SynchronizationContext.Current;
        var customSync = new CustomSyncContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(customSync);
            var syncManager = new TransactionManager(
                new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Closed))));
            await using ITransaction syncTx = await syncManager.BeginAsync(TransactionOptions.Deferred);
            _ = syncTx.Context.Transaction;
            ((IDeferredTransactionContext)syncTx.Context).IsMaterialized.Should().BeTrue();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSync);
        }
    }

    private sealed class ActionInterceptor : ITransactionLifecycleInterceptor
    {
        private readonly Func<ITransactionContext, Task> _action;
        public ActionInterceptor(Func<ITransactionContext, Task> action) => _action = action;
        public Task OnTransactionOpenedAsync(ITransactionContext context, CancellationToken cancellationToken = default) => _action(context);
    }

    [Fact]
    public async Task TransactionManager_MultiInstanceSuppressNewTxInsideSuppressSafeSavepointNamesAndPreBeginDialect_ShouldSatisfyAllContracts()
    {
        var managerA = new TransactionManager(new DelegateDbConnectionFactory(_ =>
            ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))));
        var managerB = new TransactionManager(new DelegateDbConnectionFactory(_ =>
            ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))));

        var suppressOpts = new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress };

        // 1. Multi-instance Suppress isolation + TR-23 (new transaction opened inside Suppress has valid CurrentContext)
        await managerA.ExecuteAsync(async ctxA =>
        {
            await managerB.ExecuteAsync(async ctxB =>
            {
                await managerA.ExecuteAsync(async () =>
                {
                    managerA.CurrentContext.Should().BeNull();
                    managerB.CurrentContext.Should().BeSameAs(ctxB);

                    await managerA.ExecuteAsync(innerA =>
                    {
                        managerA.CurrentContext.Should().BeSameAs(innerA);
                        return Task.CompletedTask;
                    });

                    managerA.CurrentContext.Should().BeNull();
                }, suppressOpts);

                managerA.CurrentContext.Should().BeSameAs(ctxA);
                managerB.CurrentContext.Should().BeSameAs(ctxB);
            });
        });

        // 2. Descriptive TransactionName with leading digits, hyphens, spaces, dots under UseSavepoint + Oracle/SqlServer null release SQL
        var spConn = new FaultInjectingConnection(ConnectionState.Open) { ConnectionString = "SqlServerSim" };
        var spManager = new TransactionManager(
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(spConn)),
            logger: null,
            dialects: new IDatabaseDialect[] { new SimulatedSqlServerDialect() });

        await spManager.ExecuteAsync(async outer =>
        {
            await spManager.ExecuteAsync(
                _ => Task.CompletedTask,
                new TransactionOptions
                {
                    NestedBehavior = NestedTransactionBehavior.UseSavepoint,
                    TransactionName = "2026-Billing.Create Invoice #99 (Very Long Descriptive Name Exceeding Oracle Limit)"
                });

            await spManager.ExecuteAsync(
                _ => Task.CompletedTask,
                new TransactionOptions
                {
                    NestedBehavior = NestedTransactionBehavior.UseSavepoint,
                    TransactionName = "_DirectSavepoint_09"
                });

            await spManager.ExecuteAsync(
                _ => Task.CompletedTask,
                new TransactionOptions
                {
                    NestedBehavior = NestedTransactionBehavior.UseSavepoint,
                    TransactionName = "---###..."
                });

            ISavepoint explicitSp = await outer.CreateSavepointAsync("sp_sqlserver");
            await explicitSp.ReleaseAsync();
        });

        spConn.ExecutedCommands.Should().Contain(cmd => cmd.StartsWith("SAVE TRANSACTION sp_2026_Billing", StringComparison.Ordinal));

        // 3. TR-20: Savepoint rollback failure during RollbackAsync AND DisposeAsync must poison parent transaction with SetRollbackOnly
        var corruptedConn = new FaultInjectingConnection(ConnectionState.Open)
        {
            TransactionFactory = c => new FaultInjectingTransaction(c)
            {
                ThrowNotSupportedOnNativeSavepoint = false,
                SavepointRollbackException = new InvalidOperationException("25P02 session aborted")
            }
        };
        var corruptedManager = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(corruptedConn)));

        await using (ITransaction outerTx = await corruptedManager.BeginAsync())
        {
            await using (ITransaction childSavepoint = await corruptedManager.BeginAsync(new TransactionOptions
            {
                NestedBehavior = NestedTransactionBehavior.UseSavepoint
            }))
            {
                // Exit without commit -> DisposeAsync fails to rollback savepoint -> must poison parent!
            }

            outerTx.Context.IsRollbackOnly.Should().BeTrue();
            TransactionCommitException commitEx = await Assert.ThrowsAsync<TransactionCommitException>(() => outerTx.CommitAsync());
            commitEx.IsAmbiguous.Should().BeFalse();
        }

        // 4. JoinExisting Committed -> RollbackAsync throws TransactionStateException without poisoning parent
        await managerA.ExecuteAsync(async outerCtx =>
        {
            await using ITransaction joined = await managerA.BeginAsync(new TransactionOptions
            {
                NestedBehavior = NestedTransactionBehavior.JoinExisting
            });
            await joined.CommitAsync();
            await Assert.ThrowsAsync<TransactionStateException>(() => joined.RollbackAsync());
            outerCtx.IsRollbackOnly.Should().BeFalse();
        });

        // 5. IPreBeginTransactionDialect (MySQL SET TRANSACTION READ ONLY before BeginTransactionAsync)
        var mySqlConn = new FaultInjectingConnection(ConnectionState.Closed) { ConnectionString = "MySqlSim" };
        var mySqlManager = new TransactionManager(
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(mySqlConn)),
            logger: null,
            dialects: new IDatabaseDialect[] { new SimulatedMySqlDialect() });

        await mySqlManager.ExecuteAsync(_ => Task.CompletedTask, TransactionOptions.ReadOnlyMode);
        mySqlConn.ExecutedCommands.Should().Contain("PRE_BEGIN_SET_READ_ONLY;");

        // 6. BeginAsync timeout scope enforcement + invalid timeout rejection
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            managerA.BeginAsync(new TransactionOptions { Timeout = TimeSpan.FromMilliseconds(-10) }));

        await using (ITransaction timedBegin = await managerA.BeginAsync(TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(25))))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Task.Delay(400, timedBegin.Context.CancellationToken));
        }
    }

    [Fact]
    public async Task AutonomousTransactionRunner_And_DeferredTransactionUnitOfWork_AllOverloadsAndEdgePaths_ShouldSucceed()
    {
        var manager = new TransactionManager(new DelegateDbConnectionFactory(_ =>
            ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))));

        var runner = new AutonomousTransactionRunner(manager);
        Assert.Throws<ArgumentNullException>(() => new AutonomousTransactionRunner(null!));

        var invalidTimeout = new TransactionOptions { Timeout = TimeSpan.Zero };
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => runner.ExecuteAsync(_ => Task.CompletedTask, invalidTimeout));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => runner.ExecuteAsync((_, _) => Task.CompletedTask, invalidTimeout));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => runner.ExecuteAsync(_ => Task.FromResult(1), invalidTimeout));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => runner.ExecuteAsync((_, _) => Task.FromResult(1), invalidTimeout));

        var shortTimeout = TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(25));
        using var liveCallerCts = new CancellationTokenSource();

        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            runner.ExecuteAsync(ct => Task.Delay(400, ct), shortTimeout, liveCallerCts.Token));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            runner.ExecuteAsync((_, ct) => Task.Delay(400, ct), shortTimeout, liveCallerCts.Token));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            runner.ExecuteAsync(async ct => { await Task.Delay(400, ct); return 1; }, shortTimeout, liveCallerCts.Token));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            runner.ExecuteAsync(async (_, ct) => { await Task.Delay(400, ct); return 1; }, shortTimeout, liveCallerCts.Token));

        int r1 = await runner.ExecuteAsync(_ => Task.FromResult(10));
        int r2 = await runner.ExecuteAsync((ctx, _) => Task.FromResult(ctx.State == TransactionState.Active ? 20 : 0));
        (r1 + r2).Should().Be(30);

        // DeferredTransactionUnitOfWork full coverage
        Assert.Throws<ArgumentNullException>(() => new DeferredTransactionUnitOfWork(null!));

        await using (var uow = new DeferredTransactionUnitOfWork(manager))
        {
            uow.CurrentContext.Should().BeNull();
            uow.HasMaterializedTransaction.Should().BeFalse();
            uow.OwnedTransaction.Should().BeNull();
            await uow.CommitOwnedTransactionAsync();

            ITransactionContext ensured = await uow.EnsureTransactionAsync();
            uow.HasMaterializedTransaction.Should().BeTrue();
            uow.OwnedTransaction.Should().NotBeNull();
            (await uow.EnsureTransactionAsync()).Should().BeSameAs(ensured);

            await uow.CommitOwnedTransactionAsync();
            uow.OwnedTransaction.Should().BeNull();
        }

        // Handoff from EnsureTransactionAsync to BeginExplicitTransactionAsync + eager ambient UoW path
        await manager.ExecuteAsync(async eagerCtx =>
        {
            await using var eagerUow = new DeferredTransactionUnitOfWork(manager);
            eagerUow.HasMaterializedTransaction.Should().BeTrue();
            (await eagerUow.EnsureTransactionAsync()).Should().BeSameAs(eagerCtx);
        });

        await using (var handoffUow = new DeferredTransactionUnitOfWork(manager))
        {
            _ = await handoffUow.EnsureTransactionAsync();
            await using (ITransaction customExplicit = await handoffUow.BeginExplicitTransactionAsync(TransactionOptions.Serializable))
            {
                await customExplicit.CommitAsync();
            }

            await using ITransaction handedOff = await handoffUow.BeginExplicitTransactionAsync();
            handoffUow.OwnedTransaction.Should().BeNull();
            await handedOff.CommitAsync();
        }

        // Synchronous Dispose with and without SynchronizationContext
        using (var syncUow1 = new DeferredTransactionUnitOfWork(manager))
        {
            _ = await syncUow1.EnsureTransactionAsync();
            syncUow1.Dispose();
            syncUow1.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => syncUow1.EnsureTransactionAsync().AsTask());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => syncUow1.CommitOwnedTransactionAsync());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => syncUow1.BeginExplicitTransactionAsync());
        }

        SynchronizationContext? prev = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new CustomSyncContext());
            var syncUow2 = new DeferredTransactionUnitOfWork(manager);
            _ = await syncUow2.EnsureTransactionAsync();
            syncUow2.Dispose();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prev);
        }
    }

    [Fact]
    public async Task DelegateDbConnectionFactory_WhenOpenFailsOrBroken_ShouldDisposeLeakedConnectionAndRecover()
    {
        var failingOpenConn = new FaultInjectingConnection(ConnectionState.Closed)
        {
            OpenException = new InvalidOperationException("auth rejected")
        };
        var failFactory = new DelegateDbConnectionFactory(() => failingOpenConn);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failFactory.CreateConnectionAsync().AsTask());
        failingOpenConn.DisposeCalls.Should().Be(1);

        var brokenConn = new FaultInjectingConnection(ConnectionState.Broken);
        var brokenFactory = new DelegateDbConnectionFactory(() => brokenConn);
        DbConnection reopened = await brokenFactory.CreateConnectionAsync();
        reopened.State.Should().Be(ConnectionState.Open);
        brokenConn.CloseCalls.Should().Be(1);

        var nullSyncFactory = new DelegateDbConnectionFactory(() => null!);
        Assert.Throws<InvalidOperationException>(() => nullSyncFactory.CreateConnection());
        await Assert.ThrowsAsync<InvalidOperationException>(() => nullSyncFactory.CreateConnectionAsync().AsTask());
    }

    [Fact]
    public async Task InternalGuardsAndRemainingBranches_ShouldSatisfyDefensiveContracts()
    {
        using var cts = new CancellationTokenSource();
        (CancellationToken merged1, CancellationTokenSource? l1) = CancellationTokenMerger.Merge(CancellationToken.None, cts.Token);
        merged1.Should().Be(cts.Token);
        l1.Should().BeNull();

        var conn = new FaultInjectingConnection(ConnectionState.Open);
        DbTransaction dbTx = await conn.BeginTransactionAsync();
        var sm = new TransactionStateMachine(TransactionState.Active);

        Assert.Throws<ArgumentNullException>(() => new Savepoint(dbTx, "sp", null!));
        Assert.Throws<ArgumentNullException>(() => new TransactionContext(Guid.NewGuid(), conn, dbTx, TransactionIsolationLevel.ReadCommitted, sm, null!, CancellationToken.None));

        var validCtx = new TransactionContext(Guid.NewGuid(), conn, dbTx, TransactionIsolationLevel.ReadCommitted, sm, GenericSqlDialect.Instance, CancellationToken.None);
        validCtx.SetRollbackOnly(null!);
        validCtx.RollbackOnlyReason.Should().Be(string.Empty);

        var factory = new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(conn));
        Assert.Throws<ArgumentNullException>(() => new DeferredTransactionContext(Guid.NewGuid(), null!, sm, factory, null, null, CancellationToken.None));
        Assert.Throws<ArgumentNullException>(() => new DeferredTransactionContext(Guid.NewGuid(), TransactionOptions.Deferred, null!, factory, null, null, CancellationToken.None));
        Assert.Throws<ArgumentNullException>(() => new DeferredTransactionContext(Guid.NewGuid(), TransactionOptions.Deferred, sm, null!, null, null, CancellationToken.None));

        var defCtx = new DeferredTransactionContext(Guid.NewGuid(), TransactionOptions.Deferred, new TransactionStateMachine(TransactionState.Active), factory, null, null, CancellationToken.None);
        defCtx.SetRollbackOnly(null!);
        defCtx.RollbackOnlyReason.Should().Be(string.Empty);

        Assert.Throws<ArgumentNullException>(() => new DeferredPhysicalTransaction(null!, sm, TransactionOptions.Deferred));
        Assert.Throws<ArgumentNullException>(() => new DeferredPhysicalTransaction(defCtx, null!, TransactionOptions.Deferred));

        // Pre-canceled CommitAsync on DeferredPhysicalTransaction (outside gate -> transitions to Failed)
        var defSm = new TransactionStateMachine(TransactionState.Active);
        var defCtx2 = new DeferredTransactionContext(Guid.NewGuid(), TransactionOptions.Deferred, defSm, factory, null, null, CancellationToken.None);
        await using (var defTx = new DeferredPhysicalTransaction(defCtx2, defSm, TransactionOptions.Deferred))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => defTx.CommitAsync(new CancellationToken(canceled: true)));
            defTx.State.Should().Be(TransactionState.Failed);
        }

        // Deferred ReadOnly with pre-begin dialect
        var mySqlDefConn = new FaultInjectingConnection(ConnectionState.Closed) { ConnectionString = "MySqlSim" };
        var mySqlDefMgr = new TransactionManager(
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(mySqlDefConn)),
            logger: null,
            dialects: new IDatabaseDialect[] { new SimulatedMySqlDialect() });
        await mySqlDefMgr.ExecuteAsync(async ctx =>
        {
            await ((IDeferredTransactionContext)ctx).EnsureMaterializedAsync();
        }, new TransactionOptions { DeferAcquisition = true, ReadOnly = true });
        mySqlDefConn.ExecutedCommands.Should().Contain("PRE_BEGIN_SET_READ_ONLY;");

        // SavepointTransactionScope state transitions (Committed -> Commit/Rollback, RolledBack -> Rollback)
        var mgr = new TransactionManager(new DelegateDbConnectionFactory(_ =>
            ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open)
            {
                TransactionFactory = c => new FaultInjectingTransaction(c) { ThrowNotSupportedOnNativeSavepoint = false }
            })));

        await mgr.ExecuteAsync(async _ =>
        {
            await using (ITransaction sp1 = await mgr.BeginAsync(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint, TransactionName = "lowercaseValid_1" }))
            {
                await sp1.CommitAsync();
                await Assert.ThrowsAsync<TransactionStateException>(() => sp1.CommitAsync());
                await Assert.ThrowsAsync<TransactionStateException>(() => sp1.RollbackAsync());
            }

            await using (ITransaction sp2 = await mgr.BeginAsync(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint, TransactionName = new string('a', 135) }))
            {
                await sp2.RollbackAsync();
                await sp2.RollbackAsync();
            }
        });

        // BeginAsync with Timeout + external cancelable token + Savepoint creation failure cleanup
        using var outerCallerCts = new CancellationTokenSource();
        await using (ITransaction timedWithCaller = await mgr.BeginAsync(TransactionOptions.WithTimeout(TimeSpan.FromSeconds(5)), outerCallerCts.Token))
        {
            await timedWithCaller.CommitAsync();
        }

        var noSpConn = new FaultInjectingConnection(ConnectionState.Open)
        {
            CommandException = new InvalidOperationException("savepoints disabled")
        };
        var noSpMgr = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(noSpConn)));
        await noSpMgr.ExecuteAsync(async _ =>
        {
            await Assert.ThrowsAsync<NotSupportedException>(() =>
                noSpMgr.BeginAsync(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint }));
        });

        // ApplyReadOnlyModeAsync failure when OwnsConnection = false
        var roFailConn = new FaultInjectingConnection(ConnectionState.Open)
        {
            ConnectionString = "MySqlSim",
            CommandException = new InvalidOperationException("readonly rejected")
        };
        var roFailMgr = new TransactionManager(
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(roFailConn)),
            logger: null,
            dialects: new IDatabaseDialect[] { new SimulatedMySqlDialect() });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            roFailMgr.BeginAsync(new TransactionOptions { ReadOnly = true, OwnsConnection = false }));
        roFailConn.DisposeCalls.Should().Be(0);

        // AutonomousTransactionRunner with Timeout and CancellationToken.None across all 4 overloads
        var runner = new AutonomousTransactionRunner(mgr);
        var tinyTimeout = TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(20));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() => runner.ExecuteAsync(ct => Task.Delay(300, ct), tinyTimeout));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() => runner.ExecuteAsync((_, ct) => Task.Delay(300, ct), tinyTimeout));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() => runner.ExecuteAsync(async ct => { await Task.Delay(300, ct); return 1; }, tinyTimeout));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() => runner.ExecuteAsync(async (_, ct) => { await Task.Delay(300, ct); return 1; }, tinyTimeout));

        // DeferredTransactionUnitOfWork double DisposeAsync, empty Dispose, and rolled-back OwnedTransaction
        var emptyUow = new DeferredTransactionUnitOfWork(mgr);
        emptyUow.Dispose();

        var doubleAsyncUow = new DeferredTransactionUnitOfWork(mgr);
        _ = await doubleAsyncUow.EnsureTransactionAsync();
        await doubleAsyncUow.OwnedTransaction!.RollbackAsync();
        doubleAsyncUow.CurrentContext.Should().BeNull();
        await doubleAsyncUow.DisposeAsync();
        await doubleAsyncUow.DisposeAsync();

        // AmbientTransactionScope asynchronous inner DisposeAsync path
        var holder = new AsyncLocal<ITransactionContext?>();
        var asyncInner = new AsyncDisposingTransaction(validCtx);
        var ambientScope = new AmbientTransactionScope(asyncInner, previousContext: null, holder, onDisposed: null);
        await ambientScope.DisposeAsync();
        await ambientScope.DisposeAsync();

        // MySqlDialect pre-begin + post-begin fallback & PhysicalTransaction remaining branches
        var realMySqlDialect = new MySqlDialect();
        var mySqlC1 = new FaultInjectingConnection(ConnectionState.Open);
        DbTransaction mySqlT1 = await mySqlC1.BeginTransactionAsync();
        await realMySqlDialect.ApplyPreBeginReadOnlyModeAsync(mySqlC1);
        await realMySqlDialect.ApplyReadOnlyModeAsync(mySqlC1, mySqlT1);
        var mySqlC2 = new FaultInjectingConnection(ConnectionState.Open);
        DbTransaction mySqlT2 = await mySqlC2.BeginTransactionAsync();
        await realMySqlDialect.ApplyReadOnlyModeAsync(mySqlC2, mySqlT2);

        // PhysicalTransaction empty SetRollbackOnly, post-dispatch cancel, and SanitizeTelemetryMetadata = true
        using var physCancelCts = new CancellationTokenSource();
        var physCancelConn = new FaultInjectingConnection(ConnectionState.Open)
        {
            TransactionFactory = c => new FaultInjectingTransaction(c)
            {
                OnCommitAsync = ct =>
                {
                    physCancelCts.Cancel();
                    ct.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }
            }
        };
        var physCancelMgr = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(physCancelConn)));
        await using (ITransaction pTx = await physCancelMgr.BeginAsync(new TransactionOptions { SanitizeTelemetryMetadata = true }))
        {
            TransactionCommitException pEx = await Assert.ThrowsAsync<TransactionCommitException>(() => pTx.CommitAsync(physCancelCts.Token));
            pEx.IsAmbiguous.Should().BeTrue();
        }

        await using (ITransaction emptyRbPhys = await mgr.BeginAsync(new TransactionOptions { SanitizeTelemetryMetadata = true }))
        {
            emptyRbPhys.Context.SetRollbackOnly(string.Empty);
            await Assert.ThrowsAsync<TransactionCommitException>(() => emptyRbPhys.CommitAsync());
        }

        await using (ITransaction postHookPhys = await mgr.BeginAsync(new TransactionOptions { SanitizeTelemetryMetadata = true }))
        {
            postHookPhys.Context.Enlist(new HookEnlistment
            {
                OnAfterCommit = (_, _) => throw new InvalidOperationException("post hook secret")
            });
            await Assert.ThrowsAsync<TransactionPostCommitException>(() => postHookPhys.CommitAsync());
        }

        // TransactionManager.ExecuteAsync parameterless & typed timeout branches
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            mgr.ExecuteAsync(() => Task.Delay(300, mgr.CurrentContext!.CancellationToken), TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(20)), outerCallerCts.Token));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            mgr.ExecuteAsync(async () => { await Task.Delay(300, mgr.CurrentContext!.CancellationToken); return 1; }, TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(20)), outerCallerCts.Token));
    }

    private sealed class AsyncDisposingTransaction : ITransaction
    {
        public AsyncDisposingTransaction(ITransactionContext ctx) => Context = ctx;
        public Guid TransactionId => Context.TransactionId;
        public ITransactionContext Context { get; }
        public TransactionState State => TransactionState.RolledBack;
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<ISavepoint> CreateSavepointAsync(string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async ValueTask DisposeAsync() => await Task.Yield();
    }

    [Fact]
    public async Task ChaosStress_320ConcurrentTransactionsAcross24Workers_ShouldPreserveAmbientIsolationAndZeroResourceLeaks()
    {
        int activeConnections = 0;
        int totalCreated = 0;
        int totalDisposed = 0;

        var factory = new DelegateDbConnectionFactory(_ =>
        {
            Interlocked.Increment(ref totalCreated);
            Interlocked.Increment(ref activeConnections);
            return ValueTask.FromResult<DbConnection>(new TrackingSqliteLikeConnection(() =>
            {
                Interlocked.Decrement(ref activeConnections);
                Interlocked.Increment(ref totalDisposed);
            }));
        });

        var manager = new TransactionManager(factory);
        var autonomous = new AutonomousTransactionRunner(manager);
        var exceptions = new ConcurrentQueue<Exception>();

        Task[] workers = new Task[24];
        for (int w = 0; w < workers.Length; w++)
        {
            int workerId = w;
            workers[w] = Task.Run(async () =>
            {
                for (int iter = 0; iter < 14; iter++)
                {
                    int scenario = (workerId * 14 + iter) % 5;
                    try
                    {
                        switch (scenario)
                        {
                            case 0: // Eager + Savepoint + JoinExisting commit
                                await manager.ExecuteAsync(async outer =>
                                {
                                    manager.CurrentContext.Should().BeSameAs(outer);
                                    await Task.Yield();
                                    await manager.ExecuteAsync(
                                        _ => Task.CompletedTask,
                                        new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint });
                                    await manager.ExecuteAsync(
                                        _ => Task.CompletedTask,
                                        new TransactionOptions { NestedBehavior = NestedTransactionBehavior.JoinExisting });
                                    manager.CurrentContext.Should().BeSameAs(outer);
                                });
                                break;

                            case 1: // Unmaterialized Deferred -> 0 connections
                                await manager.ExecuteAsync(async ctx =>
                                {
                                    await Task.Yield();
                                    ((IDeferredTransactionContext)ctx).IsMaterialized.Should().BeFalse();
                                }, TransactionOptions.Deferred);
                                break;

                            case 2: // Materialized Deferred + Autonomous audit + outer rollback
                                await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ExecuteAsync(async ctx =>
                                {
                                    await ((IDeferredTransactionContext)ctx).EnsureMaterializedAsync();
                                    await autonomous.ExecuteAsync(_ => Task.CompletedTask);
                                    manager.CurrentContext.Should().BeSameAs(ctx);
                                    throw new InvalidOperationException("simulated business failure");
                                }, TransactionOptions.Deferred));
                                break;

                            case 3: // Suppress + inner new transaction
                                await manager.ExecuteAsync(async outer =>
                                {
                                    await manager.ExecuteAsync(async () =>
                                    {
                                        manager.CurrentContext.Should().BeNull();
                                        await manager.ExecuteAsync(inner =>
                                        {
                                            manager.CurrentContext.Should().BeSameAs(inner);
                                            return Task.CompletedTask;
                                        });
                                    }, new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress });
                                    manager.CurrentContext.Should().BeSameAs(outer);
                                });
                                break;

                            case 4: // Explicit BeginAsync + SetRollbackOnly
                                await using (ITransaction tx = await manager.BeginAsync())
                                {
                                    tx.Context.SetRollbackOnly("stress-abort");
                                    await Assert.ThrowsAsync<TransactionCommitException>(() => tx.CommitAsync());
                                }
                                break;
                        }

                        manager.CurrentContext.Should().BeNull();
                    }
                    catch (Exception ex)
                    {
                        exceptions.Enqueue(ex);
                    }
                }
            });
        }

        await Task.WhenAll(workers);

        exceptions.Should().BeEmpty();
        activeConnections.Should().Be(0);
        totalDisposed.Should().Be(totalCreated);
        manager.CurrentContext.Should().BeNull();
    }

    [Fact]
    public async Task CoreMutantKillingVerificationSuite_ShouldVerifyAllDiagnosticsMessagesAndEdgeBranches()
    {
        // 1. CancellationTokenMerger identical cancelable token fast-path (0 linked CTS allocated)
        using (var sharedCts = new CancellationTokenSource())
        {
            (CancellationToken merged, CancellationTokenSource? linked) = CancellationTokenMerger.Merge(sharedCts.Token, sharedCts.Token);
            merged.Should().Be(sharedCts.Token);
            linked.Should().BeNull();
        }

        // 2. TransactionServiceCollectionExtensions all 4 overloads resolve IAutonomousTransactionRunner & IDeferredTransactionUnitOfWork
        var sGeneric = new ServiceCollection();
        sGeneric.AddTransaction<InMemoryOpenConnectionFactory>();
        await using (ServiceProvider p1 = sGeneric.BuildServiceProvider())
        await using (AsyncServiceScope sc1 = p1.CreateAsyncScope())
        {
            sc1.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
            sc1.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
        }

        var sAsync = new ServiceCollection();
        sAsync.AddTransaction((_, _) => ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open)));
        await using (ServiceProvider p2 = sAsync.BuildServiceProvider())
        await using (AsyncServiceScope sc2 = p2.CreateAsyncScope())
        {
            sc2.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
            sc2.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
        }

        var sSync = new ServiceCollection();
        sSync.AddTransaction(_ => (DbConnection)new FaultInjectingConnection(ConnectionState.Open));
        await using (ServiceProvider p3 = sSync.BuildServiceProvider())
        await using (AsyncServiceScope sc3 = p3.CreateAsyncScope())
        {
            sc3.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
            sc3.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
        }

        // 3. DelegateDbConnectionFactory null-return exception message assertions (CreateConnectionAsync & CreateConnection)
        var syncNullFactory = new DelegateDbConnectionFactory(() => (DbConnection)null!);
        InvalidOperationException syncNullEx = await Assert.ThrowsAsync<InvalidOperationException>(() => syncNullFactory.CreateConnectionAsync().AsTask());
        syncNullEx.Message.Should().Contain("connection factory delegate returned null");

        InvalidOperationException syncDirectNullEx = Assert.Throws<InvalidOperationException>(() => syncNullFactory.CreateConnection());
        syncDirectNullEx.Message.Should().Contain("connection factory delegate returned null");

        // 4. MySqlDialect null guards, pre-begin deduplication & exact SQL command text
        var mySqlDialect = new MySqlDialect();
        await Assert.ThrowsAsync<ArgumentNullException>(() => mySqlDialect.ApplyPreBeginReadOnlyModeAsync(null!));
        var mySqlConn = new FaultInjectingConnection(ConnectionState.Open);
        DbTransaction mySqlTx = mySqlConn.BeginTransaction();
        await mySqlDialect.ApplyPreBeginReadOnlyModeAsync(mySqlConn);
        mySqlConn.ExecutedCommands.Should().ContainSingle().Which.Should().Be("SET TRANSACTION READ ONLY;");
        await mySqlDialect.ApplyReadOnlyModeAsync(mySqlConn, mySqlTx);
        mySqlConn.ExecutedCommands.Should().HaveCount(1);
        await mySqlDialect.ApplyReadOnlyModeAsync(mySqlConn, mySqlTx);
        mySqlConn.ExecutedCommands.Should().HaveCount(2);
        ArgumentNullException mySqlNullEx = await Assert.ThrowsAsync<ArgumentNullException>(() => mySqlDialect.ApplyReadOnlyModeAsync(null!, mySqlTx));
        mySqlNullEx.ParamName.Should().Be("connection");

        // 5. AutonomousTransactionRunner: all 4 overload null guards, options normalization, timeout vs caller cancel, pre-commit cancel
        Assert.Throws<ArgumentNullException>(() => new AutonomousTransactionRunner(null!));
        var autoBaseMgr = new TransactionManager(new DelegateDbConnectionFactory(_ =>
            ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))));
        var autoRunner = new AutonomousTransactionRunner(autoBaseMgr);

        await Assert.ThrowsAsync<ArgumentNullException>(() => autoRunner.ExecuteAsync((Func<CancellationToken, Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => autoRunner.ExecuteAsync((Func<ITransactionContext, CancellationToken, Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => autoRunner.ExecuteAsync((Func<CancellationToken, Task<int>>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => autoRunner.ExecuteAsync((Func<ITransactionContext, CancellationToken, Task<int>>)null!));

        ArgumentOutOfRangeException autoZeroEx = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            autoRunner.ExecuteAsync(_ => Task.CompletedTask, new TransactionOptions { Timeout = TimeSpan.Zero }));
        autoZeroEx.Message.Should().Contain("TransactionOptions.Timeout must be greater than TimeSpan.Zero.");

        // Verify NormalizeAutonomousOptions forces OwnsConnection=true and DeferAcquisition=false even if caller passes unsafe overrides
        FaultInjectingConnection? lastAutoConn = null;
        var trackingAutoMgr = new TransactionManager(new DelegateDbConnectionFactory(_ =>
        {
            lastAutoConn = new FaultInjectingConnection(ConnectionState.Open);
            return ValueTask.FromResult<DbConnection>(lastAutoConn);
        }));
        var trackingRunner = new AutonomousTransactionRunner(trackingAutoMgr);
        int normRes = await trackingRunner.ExecuteAsync(
            (ctx, _) =>
            {
                ctx.Should().NotBeAssignableTo<IDeferredTransactionContext>();
                return Task.FromResult(7);
            },
            new TransactionOptions
            {
                OwnsConnection = false,
                DeferAcquisition = true,
                NestedBehavior = NestedTransactionBehavior.JoinExisting,
                Timeout = Timeout.InfiniteTimeSpan
            });
        normRes.Should().Be(7);
        lastAutoConn!.DisposeCalls.Should().Be(1);

        using (var liveCallerCts = new CancellationTokenSource())
        {
            await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
                trackingRunner.ExecuteAsync(
                    async ct => await Task.Delay(400, ct),
                    TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(25)),
                    liveCallerCts.Token));
        }

        using (var callerBeatsAutoTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(20)))
        {
            Exception autoCallerEx = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                trackingRunner.ExecuteAsync(
                    async ct => await Task.Delay(400, ct),
                    TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10)),
                    callerBeatsAutoTimeout.Token));
            autoCallerEx.Should().NotBeOfType<TransactionTimeoutException>();
        }

        using (var preCommitAutoCancel = new CancellationTokenSource())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                trackingRunner.ExecuteAsync(_ =>
                {
                    preCommitAutoCancel.Cancel();
                    return Task.CompletedTask;
                }, null, preCommitAutoCancel.Token));
            lastAutoConn!.LastTransaction!.CommitCalls.Should().Be(0);
        }

        // 6. TransactionManager: BeginAsync scope timeout with cancelable caller token, ExecuteAsync overload hints, >128-char savepoint name
        using (var beginCallerCts = new CancellationTokenSource())
        {
            ITransaction timedBeginTx = await autoBaseMgr.BeginAsync(
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(15)),
                beginCallerCts.Token);
            CancellationToken scopedToken = timedBeginTx.Context.CancellationToken;
            scopedToken.CanBeCanceled.Should().BeTrue();
            _ = scopedToken.WaitHandle;
            await timedBeginTx.DisposeAsync();
            Assert.Throws<ObjectDisposedException>(() => _ = scopedToken.WaitHandle);
        }

        var suppressOpts = new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress };
        InvalidOperationException voidSupEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            autoBaseMgr.ExecuteAsync(_ => Task.CompletedTask, suppressOpts));
        voidSupEx.Message.Should().Contain("Use ExecuteAsync(Func<Task>) instead");

        InvalidOperationException typedSupEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            autoBaseMgr.ExecuteAsync(_ => Task.FromResult(1), suppressOpts));
        typedSupEx.Message.Should().Contain("Use ExecuteAsync(Func<Task<TResult>>) instead");

        ArgumentOutOfRangeException mgrNegTimeout = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            autoBaseMgr.BeginAsync(new TransactionOptions { Timeout = TimeSpan.FromMilliseconds(-10) }));
        mgrNegTimeout.Message.Should().Contain("TransactionOptions.Timeout must be greater than TimeSpan.Zero.");

        await autoBaseMgr.ExecuteAsync(async outer =>
        {
            // >128-char valid-char savepoint name must be shortened cleanly
            await autoBaseMgr.ExecuteAsync(
                _ => Task.CompletedTask,
                new TransactionOptions
                {
                    NestedBehavior = NestedTransactionBehavior.UseSavepoint,
                    TransactionName = new string('a', 132)
                });
            outer.IsRollbackOnly.Should().BeFalse();
        });

        // Nested Suppress inside Suppress + unmanaged SuppressedTransactionScope
        await autoBaseMgr.ExecuteAsync(async outer =>
        {
            ITransaction sup1 = await autoBaseMgr.BeginAsync(suppressOpts);
            ITransaction sup2 = await autoBaseMgr.BeginAsync(suppressOpts);
            autoBaseMgr.CurrentContext.Should().BeNull();
            await sup2.DisposeAsync();
            autoBaseMgr.CurrentContext.Should().BeNull();
            await sup1.DisposeAsync();
            autoBaseMgr.CurrentContext.Should().BeSameAs(outer);
        });

        var standaloneHolder = new AsyncLocal<ITransactionContext?>();
        var unmanagedSuppress = new SuppressedTransactionScope(null, standaloneHolder);
        await unmanagedSuppress.CommitAsync();
        await unmanagedSuppress.DisposeAsync();

        // 7. DeferredTransactionUnitOfWork: sync Dispose (null & custom SynchronizationContext), ObjectDisposedException, custom BeginExplicitTransactionAsync
        var uowSync1 = new DeferredTransactionUnitOfWork(autoBaseMgr);
        _ = await uowSync1.EnsureTransactionAsync();
        uowSync1.OwnedTransaction.Should().NotBeNull();
        uowSync1.Dispose();
        uowSync1.Dispose();
        await uowSync1.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => uowSync1.EnsureTransactionAsync().AsTask());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => uowSync1.CommitOwnedTransactionAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => uowSync1.BeginExplicitTransactionAsync());

        SynchronizationContext? prevSyncCtx = SynchronizationContext.Current;
        var customSync = new CustomSyncContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(customSync);
            var uowSync2 = new DeferredTransactionUnitOfWork(autoBaseMgr);
            _ = await uowSync2.EnsureTransactionAsync();
            SynchronizationContext.SetSynchronizationContext(customSync);
            uowSync2.Dispose();

            // Sync materialization on DeferredTransactionContext under non-null SynchronizationContext
            await using ITransaction syncMatTx = await autoBaseMgr.BeginAsync(TransactionOptions.Deferred);
            var syncDefCtx = (IDeferredTransactionContext)syncMatTx.Context;
            syncDefCtx.ActiveConnection.Should().BeNull();
            syncDefCtx.ActiveTransaction.Should().BeNull();
            SynchronizationContext.SetSynchronizationContext(customSync);
            _ = syncMatTx.Context.Connection;
            _ = syncMatTx.Context.Transaction;
            syncDefCtx.ActiveConnection.Should().NotBeNull();
            syncDefCtx.ActiveTransaction.Should().NotBeNull();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevSyncCtx);
        }

        await using (var uowCustomExplicit = new DeferredTransactionUnitOfWork(autoBaseMgr))
        {
            _ = await uowCustomExplicit.EnsureTransactionAsync();
            await using ITransaction explicitCustom = await uowCustomExplicit.BeginExplicitTransactionAsync(
                new TransactionOptions
                {
                    IsolationLevel = TransactionIsolationLevel.Serializable,
                    DeferAcquisition = true,
                    NestedBehavior = NestedTransactionBehavior.RequireNew
                });
            explicitCustom.Context.IsolationLevel.Should().Be(TransactionIsolationLevel.Serializable);
            explicitCustom.Context.Should().NotBeAssignableTo<IDeferredTransactionContext>();
            uowCustomExplicit.OwnedTransaction.Should().NotBeNull();
        }

        // 8. DeferredPhysicalTransaction + PhysicalTransaction full OpenTelemetry Activity & Meter counters + RollbackOnly reason variants
        var activities = new ConcurrentQueue<Activity>();
        long committedCount = 0;
        long rolledBackCount = 0;
        long failedCount = 0;

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == TransactionDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => activities.Enqueue(a)
        };
        ActivitySource.AddActivityListener(activityListener);

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (inst, listener) =>
        {
            if (inst.Meter.Name == TransactionDiagnostics.SourceName)
            {
                listener.EnableMeasurementEvents(inst);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((inst, val, _, _) =>
        {
            if (inst.Name == "transactions.committed") Interlocked.Add(ref committedCount, val);
            else if (inst.Name == "transactions.rolled_back") Interlocked.Add(ref rolledBackCount, val);
            else if (inst.Name == "transactions.failed") Interlocked.Add(ref failedCount, val);
        });
        meterListener.Start();

        // Deferred commit -> committed tag + Ok status + counter
        await using (ITransaction defCommitTx = await autoBaseMgr.BeginAsync(new TransactionOptions
        {
            DeferAcquisition = true,
            ReadOnly = true
        }))
        {
            await ((IDeferredTransactionContext)defCommitTx.Context).EnsureMaterializedAsync();
            await defCommitTx.CommitAsync();
            await Assert.ThrowsAsync<TransactionStateException>(() => defCommitTx.CommitAsync());
            await Assert.ThrowsAsync<TransactionStateException>(() => defCommitTx.RollbackAsync());
            await Assert.ThrowsAsync<TransactionStateException>(() => defCommitTx.CreateSavepointAsync("sp"));
        }
        committedCount.Should().BeGreaterThanOrEqualTo(1);
        activities.Should().Contain(a => Equals(a.GetTagItem("transaction.outcome"), "committed") && a.Status == ActivityStatusCode.Ok);

        // Deferred explicit rollback + auto-dispose rollback -> rolled_back tag + counter
        long rbBefore = Interlocked.Read(ref rolledBackCount);
        await using (ITransaction defRbTx = await autoBaseMgr.BeginAsync(TransactionOptions.Deferred))
        {
            await defRbTx.RollbackAsync();
            await defRbTx.RollbackAsync();
        }
        await using (ITransaction defAutoRbTx = await autoBaseMgr.BeginAsync(TransactionOptions.Deferred))
        {
            await ((IDeferredTransactionContext)defAutoRbTx.Context).EnsureMaterializedAsync();
        }
        Interlocked.Read(ref rolledBackCount).Should().BeGreaterThanOrEqualTo(rbBefore + 2);
        activities.Should().Contain(a => Equals(a.GetTagItem("transaction.outcome"), "rolled_back"));

        // Deferred & Physical unredacted failure status (SanitizeTelemetryMetadata = false) + RollbackOnly whitespace vs non-whitespace reasons
        var failCommitConn = new FaultInjectingConnection(ConnectionState.Closed)
        {
            TransactionFactory = c => new FaultInjectingTransaction(c)
            {
                CommitException = new InvalidOperationException("UnredactedDriverFailure")
            }
        };
        var failCommitMgr = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(failCommitConn)));
        await using (ITransaction defFailTx = await failCommitMgr.BeginAsync(new TransactionOptions
        {
            DeferAcquisition = true,
            SanitizeTelemetryMetadata = false
        }))
        {
            await ((IDeferredTransactionContext)defFailTx.Context).EnsureMaterializedAsync();
            TransactionCommitException defCommitEx = await Assert.ThrowsAsync<TransactionCommitException>(() => defFailTx.CommitAsync());
            defCommitEx.Message.Should().Contain(defFailTx.TransactionId.ToString());
        }
        Interlocked.Read(ref failedCount).Should().BeGreaterThanOrEqualTo(1);
        activities.Should().Contain(a => a.Status == ActivityStatusCode.Error && a.StatusDescription == "UnredactedDriverFailure");

        foreach (bool defer in new[] { false, true })
        {
            var opts = new TransactionOptions { DeferAcquisition = defer };
            await using (ITransaction wsTx = await autoBaseMgr.BeginAsync(opts))
            {
                wsTx.Context.SetRollbackOnly("   ");
                TransactionCommitException wsEx = await Assert.ThrowsAsync<TransactionCommitException>(() => wsTx.CommitAsync());
                wsEx.Message.Should().EndWith("inner scope.");
            }

            await using (ITransaction nullReasonTx = await autoBaseMgr.BeginAsync(opts))
            {
                nullReasonTx.Context.SetRollbackOnly(null!);
                TransactionCommitException nrEx = await Assert.ThrowsAsync<TransactionCommitException>(() => nullReasonTx.CommitAsync());
                nrEx.Message.Should().EndWith("inner scope.");
            }

            await using (ITransaction reasonTx = await autoBaseMgr.BeginAsync(opts))
            {
                reasonTx.Context.SetRollbackOnly("explicit-fraud-block");
                TransactionCommitException rEx = await Assert.ThrowsAsync<TransactionCommitException>(() => reasonTx.CommitAsync());
                rEx.Message.Should().Contain("Reason: explicit-fraud-block");
            }
        }

        // 9. Internal OperationCanceledException in AutonomousTransactionRunner & TransactionManager with Timeout configured -> NOT TransactionTimeoutException
        Exception autoInternalOce = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            trackingRunner.ExecuteAsync(
                _ => throw new OperationCanceledException("internal cancel"),
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10))));
        autoInternalOce.Should().NotBeOfType<TransactionTimeoutException>();

        Exception mgrInternalOce = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            autoBaseMgr.ExecuteAsync(
                _ => throw new OperationCanceledException("internal cancel"),
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10))));
        mgrInternalOce.Should().NotBeOfType<TransactionTimeoutException>();

        // 10. Savepoint identifier boundary (63 chars exact preserved, 64 chars shortened, leading underscore preserved) + double DisposeAsync
        var spCaptureConn = new FaultInjectingConnection(ConnectionState.Open);
        var spBoundaryMgr = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(spCaptureConn)));
        await spBoundaryMgr.ExecuteAsync(async outer =>
        {
            string exact63 = "_" + new string('x', 62);
            await spBoundaryMgr.ExecuteAsync(_ => Task.CompletedTask, new TransactionOptions
            {
                NestedBehavior = NestedTransactionBehavior.UseSavepoint,
                TransactionName = exact63
            });
            spCaptureConn.ExecutedCommands.Should().Contain($"SAVEPOINT {exact63};");

            string over64 = new string('y', 64);
            await spBoundaryMgr.ExecuteAsync(_ => Task.CompletedTask, new TransactionOptions
            {
                NestedBehavior = NestedTransactionBehavior.UseSavepoint,
                TransactionName = over64
            });
            spCaptureConn.ExecutedCommands.Should().NotContain($"SAVEPOINT {over64};");

            ISavepoint manualSp = await outer.CreateSavepointAsync("_sp_manual");
            await manualSp.RollbackAsync();
            await manualSp.DisposeAsync();
            await manualSp.DisposeAsync();
        });

        // 11. SavepointTransactionScope state machine messages, RollbackOnly poison messages, and double rollback idempotency
        var spParentConn = new FaultInjectingConnection(ConnectionState.Open);
        var spParentTx = (FaultInjectingTransaction)spParentConn.BeginTransaction();
        var spParentCtx = new TransactionContext(
            Guid.NewGuid(),
            spParentConn,
            spParentTx,
            TransactionIsolationLevel.ReadCommitted,
            new TransactionStateMachine(TransactionState.Active),
            new SqliteDialect(),
            CancellationToken.None);

        int spySpRollbackCalls = 0;
        var okSavepoint = NSubstitute.Substitute.For<ISavepoint>();
        okSavepoint.Name.Returns("sp_ok");
        okSavepoint.RollbackAsync(NSubstitute.Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref spySpRollbackCalls);
                return Task.CompletedTask;
            });

        await using (var spScope1 = new SavepointTransactionScope(spParentCtx, okSavepoint))
        {
            await spScope1.CommitAsync();
            TransactionStateException spDupCommit = await Assert.ThrowsAsync<TransactionStateException>(() => spScope1.CommitAsync());
            spDupCommit.AttemptedOperation.Should().Be("Commit");
            TransactionStateException spRbAfterCommit = await Assert.ThrowsAsync<TransactionStateException>(() => spScope1.RollbackAsync());
            spRbAfterCommit.AttemptedOperation.Should().Be("Rollback");
        }

        await using (var spScope2 = new SavepointTransactionScope(spParentCtx, okSavepoint))
        {
            await spScope2.RollbackAsync();
            await spScope2.RollbackAsync();
            spySpRollbackCalls.Should().Be(1);
        }

        var failRbSavepoint = NSubstitute.Substitute.For<ISavepoint>();
        failRbSavepoint.Name.Returns("sp_poison_rb");
        failRbSavepoint.RollbackAsync(NSubstitute.Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("sp-rb-disk-fault"));

        var spParentCtx2 = new TransactionContext(
            Guid.NewGuid(),
            spParentConn,
            spParentTx,
            TransactionIsolationLevel.ReadCommitted,
            new TransactionStateMachine(TransactionState.Active),
            new SqliteDialect(),
            CancellationToken.None);
        var spScopeFailRb = new SavepointTransactionScope(spParentCtx2, failRbSavepoint);
        await Assert.ThrowsAsync<TransactionRollbackException>(() => spScopeFailRb.RollbackAsync());
        spParentCtx2.IsRollbackOnly.Should().BeTrue();
        spParentCtx2.RollbackOnlyReason.Should().Contain("Failed to rollback to savepoint 'sp_poison_rb'").And.Contain("sp-rb-disk-fault");

        var spParentCtx3 = new TransactionContext(
            Guid.NewGuid(),
            spParentConn,
            spParentTx,
            TransactionIsolationLevel.ReadCommitted,
            new TransactionStateMachine(TransactionState.Active),
            new SqliteDialect(),
            CancellationToken.None);
        var spScopeFailDisp = new SavepointTransactionScope(spParentCtx3, failRbSavepoint);
        await spScopeFailDisp.DisposeAsync();
        spParentCtx3.IsRollbackOnly.Should().BeTrue();
        spParentCtx3.RollbackOnlyReason.Should().Contain("Failed to auto-rollback savepoint 'sp_poison_rb' during disposal").And.Contain("sp-rb-disk-fault");

        // 12. DeferredPhysicalTransaction null options + DeferredTransactionContext disposed guards & cross-thread ActiveConnection/ActiveTransaction isolation
        var dummyDefCtx = new DeferredTransactionContext(
            Guid.NewGuid(),
            TransactionOptions.Deferred,
            new TransactionStateMachine(TransactionState.Active),
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))),
            null,
            null,
            CancellationToken.None);
        Assert.Throws<ArgumentNullException>(() => new DeferredPhysicalTransaction(dummyDefCtx, new TransactionStateMachine(TransactionState.Active), null!));
        Assert.Throws<ArgumentNullException>(() => dummyDefCtx.Enlist(null!));
        await dummyDefCtx.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => _ = dummyDefCtx.Connection);
        Assert.Throws<ObjectDisposedException>(() => _ = dummyDefCtx.Transaction);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => dummyDefCtx.EnsureMaterializedAsync().AsTask());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => dummyDefCtx.CreateSavepointAsync("sp"));
        Assert.Throws<ObjectDisposedException>(() => dummyDefCtx.Enlist(new HookEnlistment()));

        var inInterceptorTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInterceptorTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gatingInterceptor = new ActionInterceptor(async _ =>
        {
            inInterceptorTcs.TrySetResult();
            await releaseInterceptorTcs.Task;
        });
        var crossThreadDefCtx = new DeferredTransactionContext(
            Guid.NewGuid(),
            TransactionOptions.Deferred,
            new TransactionStateMachine(TransactionState.Active),
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))),
            null,
            new[] { gatingInterceptor },
            CancellationToken.None);
        Task matTask = crossThreadDefCtx.EnsureMaterializedAsync().AsTask();
        await inInterceptorTcs.Task;
        (DbConnection? foreignConn, DbTransaction? foreignTx) = await Task.Run(() => (crossThreadDefCtx.ActiveConnection, crossThreadDefCtx.ActiveTransaction));
        foreignConn.Should().BeNull();
        foreignTx.Should().BeNull();
        releaseInterceptorTcs.TrySetResult();
        await matTask;
        (DbConnection? postConn, DbTransaction? postTx) = await Task.Run(() => (crossThreadDefCtx.ActiveConnection, crossThreadDefCtx.ActiveTransaction));
        postConn.Should().NotBeNull();
        postTx.Should().NotBeNull();

        // 13. DeferredTransactionUnitOfWork rollback count assertions on Dispose/DisposeAsync & BeginExplicitTransactionAsync handoff
        FaultInjectingConnection? uowDispSyncConn = null;
        var uowDispMgr = new TransactionManager(new DelegateDbConnectionFactory(_ =>
        {
            uowDispSyncConn = new FaultInjectingConnection(ConnectionState.Open);
            return ValueTask.FromResult<DbConnection>(uowDispSyncConn);
        }));
        var uowRoll1 = new DeferredTransactionUnitOfWork(uowDispMgr);
        _ = await uowRoll1.EnsureTransactionAsync();
        uowRoll1.Dispose();
        uowDispSyncConn!.LastTransaction!.RollbackCalls.Should().Be(1);
        uowRoll1.Dispose();
        uowDispSyncConn.LastTransaction.RollbackCalls.Should().Be(1);

        var uowRoll2 = new DeferredTransactionUnitOfWork(uowDispMgr);
        _ = await uowRoll2.EnsureTransactionAsync();
        await uowRoll2.DisposeAsync();
        uowDispSyncConn.LastTransaction!.RollbackCalls.Should().Be(1);
        await uowRoll2.DisposeAsync();
        uowDispSyncConn.LastTransaction.RollbackCalls.Should().Be(1);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => uowRoll2.CommitOwnedTransactionAsync());

        await using (var uowHandoff = new DeferredTransactionUnitOfWork(uowDispMgr))
        {
            _ = await uowHandoff.EnsureTransactionAsync();
            ITransaction? ownedRef = uowHandoff.OwnedTransaction;
            ownedRef.Should().NotBeNull();
            await using ITransaction handedOff = await uowHandoff.BeginExplicitTransactionAsync();
            handedOff.Should().BeSameAs(ownedRef);
            uowHandoff.OwnedTransaction.Should().BeNull();
        }

        // 14. Same-frame BeginAsync ambient node restoration & timeout cleanup across Deferred, Savepoint, JoinExisting, Zero Timeout, and hyphenated savepoint naming
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            autoBaseMgr.BeginAsync(new TransactionOptions { Timeout = TimeSpan.Zero }));

        ITransaction sameFrameDef = await autoBaseMgr.BeginAsync(TransactionOptions.Deferred);
        autoBaseMgr.CurrentContext.Should().BeSameAs(sameFrameDef.Context);
        await sameFrameDef.DisposeAsync();
        autoBaseMgr.CurrentContext.Should().BeNull();

        ITransaction sameFrameOuter = await autoBaseMgr.BeginAsync();
        using (var spTimeoutCaller = new CancellationTokenSource())
        {
            ITransaction sameFrameSp = await autoBaseMgr.BeginAsync(
                new TransactionOptions
                {
                    NestedBehavior = NestedTransactionBehavior.UseSavepoint,
                    TransactionName = "order-line-item",
                    Timeout = TimeSpan.FromSeconds(10)
                },
                spTimeoutCaller.Token);
            autoBaseMgr.CurrentContext.Should().BeSameAs(sameFrameSp.Context);
            await sameFrameSp.DisposeAsync();
        }
        autoBaseMgr.CurrentContext.Should().BeSameAs(sameFrameOuter.Context);

        ITransaction sameFrameJoin = await autoBaseMgr.BeginAsync(new TransactionOptions
        {
            NestedBehavior = NestedTransactionBehavior.JoinExisting,
            Timeout = TimeSpan.FromSeconds(10)
        });
        await sameFrameJoin.DisposeAsync();
        autoBaseMgr.CurrentContext.Should().BeSameAs(sameFrameOuter.Context);
        await sameFrameOuter.DisposeAsync();
        autoBaseMgr.CurrentContext.Should().BeNull();

        spCaptureConn.ExecutedCommands.Clear();
        await spBoundaryMgr.ExecuteAsync(async _ =>
        {
            await spBoundaryMgr.ExecuteAsync(
                _ => Task.CompletedTask,
                new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint, TransactionName = "ord-item" });
        });
        spCaptureConn.ExecutedCommands.Should().Contain(sql => sql.StartsWith("SAVEPOINT sp_ord_item_", StringComparison.Ordinal) && sql.Length == "SAVEPOINT sp_ord_item_12345678;".Length);

        // Null factory return error message in PhysicalTransactionHelper
        var nullAsyncMgr = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(null!)));
        InvalidOperationException nullHelperEx = await Assert.ThrowsAsync<InvalidOperationException>(() => nullAsyncMgr.BeginAsync());
        nullHelperEx.Message.Should().Be("The configured IDbConnectionFactory returned a null DbConnection instance.");

        // 15. Final targeted Core branch & guard assertions:
        // a) Unmanaged SuppressedTransactionScope suppresses CurrentContext on active TransactionManager
        await autoBaseMgr.ExecuteAsync(async _ =>
        {
            var holder = new AsyncLocal<ITransactionContext?>();
            await using var unmanagedSup = new SuppressedTransactionScope(null, holder);
            autoBaseMgr.CurrentContext.Should().BeNull();
        });

        // b) DeferredTransactionUnitOfWork disposed check when ambient CurrentContext IS non-null + foreign ambient non-handoff
        await autoBaseMgr.ExecuteAsync(async _ =>
        {
            await Assert.ThrowsAsync<ObjectDisposedException>(() => uowSync1.EnsureTransactionAsync().AsTask());
        });

        await using (var uowForeign = new DeferredTransactionUnitOfWork(uowDispMgr))
        {
            _ = await uowForeign.EnsureTransactionAsync();
            ITransaction? origOwned = uowForeign.OwnedTransaction;
            await using ITransaction foreignOuter = await uowDispMgr.BeginAsync();
            await using ITransaction nonHanded = await uowForeign.BeginExplicitTransactionAsync();
            nonHanded.Should().NotBeSameAs(origOwned);
        }

        // c) Materialized-then-disposed DeferredTransactionContext throws ObjectDisposedException on fast-paths + invalid savepoint before materialization
        int unmatOpens = 0;
        var unmatDefCtx = new DeferredTransactionContext(
            Guid.NewGuid(),
            TransactionOptions.Deferred,
            new TransactionStateMachine(TransactionState.Active),
            new DelegateDbConnectionFactory(_ =>
            {
                Interlocked.Increment(ref unmatOpens);
                return ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open));
            }),
            null,
            null,
            CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentException>(() => unmatDefCtx.CreateSavepointAsync("bad;sp"));
        unmatOpens.Should().Be(0);

        await unmatDefCtx.EnsureMaterializedAsync();
        await unmatDefCtx.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => _ = unmatDefCtx.Connection);
        Assert.Throws<ObjectDisposedException>(() => _ = unmatDefCtx.Transaction);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => unmatDefCtx.EnsureMaterializedAsync().AsTask());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => unmatDefCtx.CreateSavepointAsync("sp_ok"));

        // d) Thread-offload proof under non-null SynchronizationContext vs inline under null SynchronizationContext
        int callerThread = Environment.CurrentManagedThreadId;
        int syncOpenThread = -1;
        int syncDisposeThread = -1;
        var threadCheckMgr = new TransactionManager(new DelegateDbConnectionFactory(_ =>
        {
            syncOpenThread = Environment.CurrentManagedThreadId;
            return ValueTask.FromResult<DbConnection>(new TrackingSqliteLikeConnection(() =>
                syncDisposeThread = Environment.CurrentManagedThreadId));
        }));
        SynchronizationContext? savedCtx = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new CustomSyncContext());
            await using (ITransaction thDefTx = await threadCheckMgr.BeginAsync(TransactionOptions.Deferred))
            {
                SynchronizationContext.SetSynchronizationContext(new CustomSyncContext());
                _ = thDefTx.Context.Connection;
                syncOpenThread.Should().NotBe(callerThread);
            }

            var thUow = new DeferredTransactionUnitOfWork(threadCheckMgr);
            _ = await thUow.EnsureTransactionAsync();
            callerThread = Environment.CurrentManagedThreadId;
            SynchronizationContext.SetSynchronizationContext(new CustomSyncContext());
            thUow.Dispose();
            syncDisposeThread.Should().NotBe(callerThread);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(savedCtx);
        }

        // e) Spy ITransactionManager pre-commit ThrowIfCancellationRequested in TransactionManager & AutonomousTransactionRunner + linked timeout cancel propagation
        using (var spyCancelCts = new CancellationTokenSource())
        {
            ITransaction spyTx = Substitute.For<ITransaction>();
            var spyMgr = Substitute.For<ITransactionManager>();
            spyMgr.BeginAsync(Arg.Any<TransactionOptions?>(), Arg.Any<CancellationToken>()).Returns(spyTx);
            var spyAuto = new AutonomousTransactionRunner(spyMgr);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                spyAuto.ExecuteAsync(_ =>
                {
                    spyCancelCts.Cancel();
                    return Task.CompletedTask;
                }, null, spyCancelCts.Token));
            await spyTx.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        }

        using (var beginLinkedCancel = new CancellationTokenSource())
        {
            await using ITransaction linkedBeginTx = await autoBaseMgr.BeginAsync(
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(20)),
                beginLinkedCancel.Token);
            beginLinkedCancel.Cancel();
            linkedBeginTx.Context.CancellationToken.IsCancellationRequested.Should().BeTrue();
        }

        using (var execLinkedCancel = new CancellationTokenSource())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                autoBaseMgr.ExecuteAsync(ctx =>
                {
                    execLinkedCancel.Cancel();
                    ctx.CancellationToken.IsCancellationRequested.Should().BeTrue();
                    return Task.CompletedTask;
                }, TransactionOptions.WithTimeout(TimeSpan.FromSeconds(20)), execLinkedCancel.Token));
        }

        // f) Activity tag "rolled_back" specifically on PhysicalTransaction auto-rollback DisposeAsync & SavepointTransactionScope Commit state message
        await using (ITransaction namedAutoRb = await autoBaseMgr.BeginAsync(new TransactionOptions { TransactionName = "AutoRbExactSpan" }))
        {
            // Dispose without CommitAsync -> auto-rollback
        }
        activities.Should().Contain(a => Equals(a.GetTagItem("transaction.name"), "AutoRbExactSpan") && Equals(a.GetTagItem("transaction.outcome"), "rolled_back"));

        // g) CurrentContext remains null during IDbConnectionFactory.CreateConnectionAsync (IsDisposed = true initial state)
        TransactionManager? reentrantCheckMgr = null;
        reentrantCheckMgr = new TransactionManager(new DelegateDbConnectionFactory(_ =>
        {
            reentrantCheckMgr!.CurrentContext.Should().BeNull();
            return ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open));
        }));
        await using (ITransaction checkOpenTx = await reentrantCheckMgr.BeginAsync())
        {
            reentrantCheckMgr.CurrentContext.Should().BeSameAs(checkOpenTx.Context);
        }

        // h) ExecuteAsync with zero timeout, ExecuteAsync without timeout + cancelable token, Suppress pre-commit cancel, and BeginAsync scope timeout disposal
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            autoBaseMgr.ExecuteAsync(() => Task.CompletedTask, new TransactionOptions { Timeout = TimeSpan.Zero }));

        using (var nonTimedCallerCts = new CancellationTokenSource())
        {
            await autoBaseMgr.ExecuteAsync(_ => Task.CompletedTask, TransactionOptions.Default, nonTimedCallerCts.Token);
        }

        using (var suppressPreCommitCancel = new CancellationTokenSource())
        {
            ITransaction? capturedSuppressed = null;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                autoBaseMgr.ExecuteAsync(() =>
                {
                    suppressPreCommitCancel.Cancel();
                    return Task.CompletedTask;
                }, suppressOpts, suppressPreCommitCancel.Token));
            _ = capturedSuppressed;
        }

        ITransaction defTimedScope = await autoBaseMgr.BeginAsync(new TransactionOptions
        {
            DeferAcquisition = true,
            Timeout = TimeSpan.FromSeconds(20)
        });
        CancellationToken defScopedToken = defTimedScope.Context.CancellationToken;
        _ = defScopedToken.WaitHandle;
        await defTimedScope.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => _ = defScopedToken.WaitHandle);

        CancellationToken interceptorScopedToken = default;
        var failingInterceptorMgr = new TransactionManager(
            new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open))),
            lifecycleInterceptors: new[]
            {
                new ActionInterceptor(ctx =>
                {
                    interceptorScopedToken = ctx.CancellationToken;
                    _ = interceptorScopedToken.WaitHandle;
                    throw new InvalidOperationException("interceptor abort");
                })
            });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failingInterceptorMgr.BeginAsync(TransactionOptions.WithTimeout(TimeSpan.FromSeconds(20))));
        failingInterceptorMgr.CurrentContext.Should().BeNull();
        Assert.Throws<ObjectDisposedException>(() => _ = interceptorScopedToken.WaitHandle);
    }

    private sealed class InMemoryOpenConnectionFactory : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new FaultInjectingConnection(ConnectionState.Open);

        public ValueTask<DbConnection> CreateConnectionAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<DbConnection>(new FaultInjectingConnection(ConnectionState.Open));
    }

    private sealed class TrackingSqliteLikeConnection : DbConnection
    {
        private readonly Action _onDisposed;
        private ConnectionState _state = ConnectionState.Open;
        private int _disposed;

        public TrackingSqliteLikeConnection(Action onDisposed) => _onDisposed = onDisposed;

        [AllowNull]
        public override string ConnectionString { get; set; } = "Tracking";
        public override string Database => "Track";
        public override string DataSource => "Track";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => _state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => _state = ConnectionState.Closed;
        public override void Open() => _state = ConnectionState.Open;
        protected override DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) =>
            new FaultInjectingTransaction(new FaultInjectingConnection(ConnectionState.Open), isolationLevel);
        protected override DbCommand CreateDbCommand() =>
            new FaultInjectingCommand(new FaultInjectingConnection(ConnectionState.Open));

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _state = ConnectionState.Closed;
                _onDisposed();
            }
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _state = ConnectionState.Closed;
                _onDisposed();
            }
            return base.DisposeAsync();
        }
    }
}
