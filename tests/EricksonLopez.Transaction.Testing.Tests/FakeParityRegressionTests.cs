// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Transaction.Exceptions;
using Xunit;

namespace EricksonLopez.Transaction.Testing.Tests;

public sealed class FakeParityRegressionTests
{
    private sealed class RecordingEnlistment : ITransactionEnlistment
    {
        public List<string> Events { get; } = new();
        public Action<ITransactionContext>? OnBeforeCommit { get; init; }
        public Exception? AfterCommitError { get; init; }
        public Exception? AfterRollbackError { get; init; }
        public Exception? OnExceptionError { get; init; }

        public Task BeforeCommitAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            Events.Add("BeforeCommit");
            OnBeforeCommit?.Invoke(context);
            return Task.CompletedTask;
        }

        public Task AfterCommitAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            Events.Add("AfterCommit");
            if (AfterCommitError is not null)
            {
                throw AfterCommitError;
            }

            return Task.CompletedTask;
        }

        public Task AfterRollbackAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            Events.Add("AfterRollback");
            if (AfterRollbackError is not null)
            {
                throw AfterRollbackError;
            }

            return Task.CompletedTask;
        }

        public Task OnExceptionAsync(ITransactionContext context, Exception exception, CancellationToken cancellationToken = default)
        {
            Events.Add($"OnException:{exception.GetType().Name}");
            if (OnExceptionError is not null)
            {
                throw OnExceptionError;
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task FakeTransaction_ShouldEnforceStateMachineMessagesAndRollbackOnlySemantics()
    {
        var committedTx = new FakeTransaction();
        await committedTx.CommitAsync();
        committedTx.State.Should().Be(TransactionState.Committed);

        TransactionStateException secondCommitEx = await Assert.ThrowsAsync<TransactionStateException>(() => committedTx.CommitAsync());
        secondCommitEx.AttemptedOperation.Should().Be("Commit");
        secondCommitEx.ActualState.Should().Be(TransactionState.Committed);

        TransactionStateException rollbackAfterCommitEx = await Assert.ThrowsAsync<TransactionStateException>(() => committedTx.RollbackAsync());
        rollbackAfterCommitEx.AttemptedOperation.Should().Be("Rollback");

        TransactionStateException spAfterCommitEx = await Assert.ThrowsAsync<TransactionStateException>(() => committedTx.CreateSavepointAsync("sp1"));
        spAfterCommitEx.AttemptedOperation.Should().Be("CreateSavepoint");

        var rolledBackTx = new FakeTransaction();
        var enlistment = new RecordingEnlistment
        {
            AfterRollbackError = new InvalidOperationException("secondary rollback hook error")
        };
        rolledBackTx.Context.Enlist(enlistment);

        await rolledBackTx.RollbackAsync();
        await rolledBackTx.RollbackAsync();
        rolledBackTx.RollbackCount.Should().Be(1);
        rolledBackTx.State.Should().Be(TransactionState.RolledBack);
        enlistment.Events.Should().ContainSingle().Which.Should().Be("AfterRollback");

        await Assert.ThrowsAsync<TransactionStateException>(() => rolledBackTx.CommitAsync());

        // Rollback-only WITH reason
        var poisonedTx = new FakeTransaction();
        poisonedTx.Context.SetRollbackOnly("validation failed");
        poisonedTx.Context.IsRollbackOnly.Should().BeTrue();
        poisonedTx.Context.SetRollbackOnly("second reason ignored");

        TransactionCommitException commitEx = await Assert.ThrowsAsync<TransactionCommitException>(() => poisonedTx.CommitAsync());
        commitEx.IsAmbiguous.Should().BeFalse();
        commitEx.Message.Should().Contain("Reason: validation failed").And.NotContain("second reason ignored");
        poisonedTx.RollbackCount.Should().Be(1);
        poisonedTx.State.Should().Be(TransactionState.RolledBack);

        // Rollback-only WITHOUT reason (null SetRollbackOnly)
        var nullReasonTx = new FakeTransaction();
        nullReasonTx.Context.SetRollbackOnly(null!);
        TransactionCommitException noReasonEx = await Assert.ThrowsAsync<TransactionCommitException>(() => nullReasonTx.CommitAsync());
        noReasonEx.Message.Should().EndWith("marked rollback-only.");
        nullReasonTx.RollbackCount.Should().Be(1);

        // Commit failure invokes OnExceptionAsync
        var commitFailHook = new RecordingEnlistment();
        var commitFailTx = new FakeTransaction { ExceptionToThrowOnCommit = new InvalidOperationException("commit fault") };
        commitFailTx.Context.Enlist(commitFailHook);
        await Assert.ThrowsAsync<InvalidOperationException>(() => commitFailTx.CommitAsync());
        commitFailHook.Events.Should().Contain("OnException:InvalidOperationException");
    }

    [Fact]
    public async Task FakeTransaction_BeforeCommitRollbackOnlyPostCommitFailureAndDisposeIdempotency_ShouldMatchPhysicalTransaction()
    {
        var tx1 = new FakeTransaction();
        tx1.Context.Enlist(new RecordingEnlistment
        {
            OnBeforeCommit = ctx => ctx.SetRollbackOnly("late hook veto")
        });

        TransactionCommitException vetoEx = await Assert.ThrowsAsync<TransactionCommitException>(() => tx1.CommitAsync());
        vetoEx.IsAmbiguous.Should().BeFalse();
        vetoEx.Message.Should().Contain("Reason: late hook veto");
        tx1.RollbackCount.Should().Be(1);
        tx1.State.Should().Be(TransactionState.RolledBack);

        var tx2 = new FakeTransaction();
        var postCommitHook = new RecordingEnlistment
        {
            AfterCommitError = new InvalidOperationException("cache publish failed"),
            OnExceptionError = new InvalidOperationException("suppressed onException failure")
        };
        tx2.Context.Enlist(postCommitHook);

        TransactionPostCommitException postEx = await Assert.ThrowsAsync<TransactionPostCommitException>(() => tx2.CommitAsync());
        postEx.Message.Should().Be($"The transaction '{tx2.TransactionId}' was committed, but one or more post-commit hooks failed.");
        tx2.State.Should().Be(TransactionState.Committed);
        tx2.CommitCount.Should().Be(1);

        await tx2.DisposeAsync();
        tx2.RollbackCount.Should().Be(0);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => tx2.CommitAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => tx2.RollbackAsync());

        // Auto-rollback on DisposeAsync with enlistments + idempotent second DisposeAsync
        int disposedCallbacks = 0;
        var autoRollbackHook = new RecordingEnlistment();
        var activeWithHook = new FakeTransaction(onDisposed: () => disposedCallbacks++);
        activeWithHook.Context.Enlist(autoRollbackHook);
        await activeWithHook.DisposeAsync();
        await activeWithHook.DisposeAsync();
        disposedCallbacks.Should().Be(1);
        autoRollbackHook.Events.Should().ContainSingle().Which.Should().Be("AfterRollback");
        activeWithHook.State.Should().Be(TransactionState.RolledBack);

        // Auto-rollback on DisposeAsync without enlistments
        var activeNoHook = new FakeTransaction();
        await activeNoHook.DisposeAsync();
        activeNoHook.State.Should().Be(TransactionState.RolledBack);

        // Failed transaction transitions to Disposed on DisposeAsync
        var failedTx = new FakeTransaction { ExceptionToThrowOnRollback = new InvalidOperationException("rb fail") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => failedTx.RollbackAsync());
        failedTx.State.Should().Be(TransactionState.Failed);
        await failedTx.DisposeAsync();
        failedTx.State.Should().Be(TransactionState.Disposed);
    }

    [Fact]
    public async Task FakeTransactionManager_And_FakeAutonomousTransactionRunner_AllOverloadsSuppressAndTimeouts_ShouldMatchCoreEngine()
    {
        var manager = new FakeTransactionManager();

        // Same-frame BeginAsync stack push & pop restoration
        ITransaction sameFrameOuter = await manager.BeginAsync();
        ITransaction sameFrameInner = await manager.BeginAsync();
        manager.CurrentContext.Should().BeSameAs(sameFrameInner.Context);
        await sameFrameInner.DisposeAsync();
        manager.CurrentContext.Should().BeSameAs(sameFrameOuter.Context);
        await sameFrameOuter.DisposeAsync();
        manager.CurrentContext.Should().BeNull();

        // Explicit CurrentContext setter (non-null and null)
        var manualCtx = new FakeTransactionContext();
        manager.CurrentContext = manualCtx;
        manager.CurrentContext.Should().BeSameAs(manualCtx);
        manager.CurrentContext = null;
        manager.CurrentContext.Should().BeNull();

        // Null guards on all 4 FakeTransactionManager.ExecuteAsync overloads
        await Assert.ThrowsAsync<ArgumentNullException>(() => manager.ExecuteAsync((Func<ITransactionContext, Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => manager.ExecuteAsync((Func<Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => manager.ExecuteAsync((Func<ITransactionContext, Task<int>>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => manager.ExecuteAsync((Func<Task<int>>)null!));

        var suppress = new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress };

        // Suppressed BeginAsync direct inspection (.Context and CreateSavepointAsync errors + DisposeAsync state)
        ITransaction rawSuppressed = await manager.BeginAsync(suppress);
        InvalidOperationException ctxEx = Assert.Throws<InvalidOperationException>(() => _ = rawSuppressed.Context);
        ctxEx.Message.Should().Be("A suppressed transaction scope does not provide an active ITransactionContext.");
        InvalidOperationException spEx = await Assert.ThrowsAsync<InvalidOperationException>(() => rawSuppressed.CreateSavepointAsync("sp"));
        spEx.Message.Should().Be("Cannot create savepoints on a suppressed transaction scope.");
        await rawSuppressed.DisposeAsync();
        rawSuppressed.State.Should().Be(TransactionState.Disposed);

        await manager.ExecuteAsync(async outer =>
        {
            manager.CurrentContext.Should().BeSameAs(outer);

            await manager.ExecuteAsync(async () =>
            {
                manager.CurrentContext.Should().BeNull();

                await manager.ExecuteAsync(innerInSuppress =>
                {
                    manager.CurrentContext.Should().BeSameAs(innerInSuppress);
                    return Task.CompletedTask;
                });

                manager.CurrentContext.Should().BeNull();
            }, suppress);

            manager.CurrentContext.Should().BeSameAs(outer);
        });

        manager.CurrentContext.Should().BeNull();

        InvalidOperationException voidSupEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.ExecuteAsync(_ => Task.CompletedTask, suppress));
        voidSupEx.Message.Should().Contain("Use ExecuteAsync(Func<Task>) instead");

        InvalidOperationException typedSupEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.ExecuteAsync(_ => Task.FromResult(1), suppress));
        typedSupEx.Message.Should().Contain("Use ExecuteAsync(Func<Task<TResult>>) instead");

        int supResult = await manager.ExecuteAsync(() => Task.FromResult(99), suppress);
        supResult.Should().Be(99);

        // Timeout vs caller cancel + pre-commit ThrowIfCancellationRequested on FakeTransactionManager
        var shortTimeout = TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(25));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            manager.ExecuteAsync(async ctx => await Task.Delay(300, ctx.CancellationToken), shortTimeout));

        using var liveCts = new CancellationTokenSource();
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            manager.ExecuteAsync(async ctx => await Task.Delay(300, ctx.CancellationToken), shortTimeout, liveCts.Token));

        Exception mgrInternalOce = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            manager.ExecuteAsync(
                _ => throw new OperationCanceledException("internal cancel"),
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10))));
        mgrInternalOce.Should().NotBeOfType<TransactionTimeoutException>();

        using var callerCancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        Exception callerEx = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.ExecuteAsync(
                async ctx => await Task.Delay(300, ctx.CancellationToken),
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10)),
                callerCancelCts.Token));
        callerEx.Should().NotBeOfType<TransactionTimeoutException>();

        using var preCommitMgrCancel = new CancellationTokenSource();
        int beforeMgrIdx = manager.StartedTransactions.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.ExecuteAsync(() =>
            {
                preCommitMgrCancel.Cancel();
                return Task.CompletedTask;
            }, TransactionOptions.Default, preCommitMgrCancel.Token));
        manager.StartedTransactions[beforeMgrIdx].CommitCount.Should().Be(0);

        // FakeAutonomousTransactionRunner: null guards on all 4 overloads, manager-less + manager-bound, custom IsolationLevel, timeout & cancel
        var standaloneRunner = new FakeAutonomousTransactionRunner();
        await Assert.ThrowsAsync<ArgumentNullException>(() => standaloneRunner.ExecuteAsync((Func<CancellationToken, Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => standaloneRunner.ExecuteAsync((Func<ITransactionContext, CancellationToken, Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => standaloneRunner.ExecuteAsync((Func<CancellationToken, Task<int>>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => standaloneRunner.ExecuteAsync((Func<ITransactionContext, CancellationToken, Task<int>>)null!));

        await standaloneRunner.ExecuteAsync((ctx, _) =>
        {
            ctx.IsolationLevel.Should().Be(TransactionIsolationLevel.Serializable);
            return Task.CompletedTask;
        }, TransactionOptions.Serializable);
        standaloneRunner.AutonomousTransactions.Should().ContainSingle();

        var runner = new FakeAutonomousTransactionRunner(manager);
        await manager.ExecuteAsync(async outerCtx =>
        {
            int val = await runner.ExecuteAsync((autoCtx, _) =>
            {
                manager.CurrentContext.Should().BeSameAs(autoCtx);
                autoCtx.IsolationLevel.Should().Be(TransactionIsolationLevel.RepeatableRead);
                return Task.FromResult(123);
            }, new TransactionOptions { IsolationLevel = TransactionIsolationLevel.RepeatableRead });
            val.Should().Be(123);
            manager.CurrentContext.Should().BeSameAs(outerCtx);
        });

        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            runner.ExecuteAsync(async (autoCtx, _) => await Task.Delay(300, autoCtx.CancellationToken), shortTimeout));

        using var liveRunnerCts = new CancellationTokenSource();
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            runner.ExecuteAsync(async ct => await Task.Delay(300, ct), shortTimeout, liveRunnerCts.Token));

        Exception runnerInternalOce = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            runner.ExecuteAsync(
                _ => throw new OperationCanceledException("internal cancel"),
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10))));
        runnerInternalOce.Should().NotBeOfType<TransactionTimeoutException>();

        using var callerRunnerCancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        Exception runnerCallerEx = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteAsync(
                async ct => await Task.Delay(300, ct),
                TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10)),
                callerRunnerCancel.Token));
        runnerCallerEx.Should().NotBeOfType<TransactionTimeoutException>();

        using var noTimeoutRunnerCancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteAsync(async ct => await Task.Delay(300, ct), null, noTimeoutRunnerCancel.Token));

        using var preCommitRunnerCancel = new CancellationTokenSource();
        int beforeAutoCount = runner.AutonomousTransactions.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteAsync(_ =>
            {
                preCommitRunnerCancel.Cancel();
                return Task.CompletedTask;
            }, null, preCommitRunnerCancel.Token));
        runner.AutonomousTransactions[beforeAutoCount].CommitCount.Should().Be(0);
    }
}
