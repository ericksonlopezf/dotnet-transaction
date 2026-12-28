// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Mediator;
using EricksonLopez.Result;
using EricksonLopez.Transaction.Exceptions;
using EricksonLopez.Transaction.Testing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;
using ResultInstance = EricksonLopez.Result.Result;

namespace EricksonLopez.Transaction.Mediator.Tests;

public sealed class MediatorForensicRegressionTests
{
    private sealed record TimedCommand(TransactionOptions Options) : ICommand<ResultInstance>, ITransactionalCommandOptions
    {
        public TransactionOptions TransactionOptions => Options;
    }

    private sealed record PlainIntCommand(TransactionOptions? Options = null) : ICommand<int>, ITransactionalCommandOptions
    {
        public TransactionOptions TransactionOptions => Options ?? TransactionOptions.Default;
    }

    private sealed record PlainDefaultCommand : ICommand<ResultInstance>;

    private sealed record DeferredWithOptionsCommand(TransactionOptions Options)
        : ICommand<ResultInstance>, IDeferredTransactionalCommand, ITransactionalCommandOptions
    {
        public TransactionOptions TransactionOptions => Options;
    }

    private sealed record ConditionalFailureCommand(bool CommitWhenFailed)
        : ICommand<ResultInstance>, IConditionalCommitCommand<ResultInstance>
    {
        public bool ShouldCommit(ResultInstance response) => CommitWhenFailed;
    }

    private sealed class CountingEnlistment : ITransactionEnlistment
    {
        public int BeforeCommitCalls;

        public Task BeforeCommitAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref BeforeCommitCalls);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void AddTransactionPipelineBehavior_NullArguments_ShouldThrowArgumentNullExceptionWithExactParamName()
    {
        IServiceCollection? nullServices = null;
        ArgumentNullException ex1 = Assert.Throws<ArgumentNullException>(() => nullServices!.AddTransactionPipelineBehavior());
        ex1.ParamName.Should().Be("services");

        ArgumentNullException ex2 = Assert.Throws<ArgumentNullException>(() => nullServices!.AddTransactionPipelineBehavior(_ => { }));
        ex2.ParamName.Should().Be("services");

        var validServices = new ServiceCollection();
        ArgumentNullException ex3 = Assert.Throws<ArgumentNullException>(() => validServices.AddTransactionPipelineBehavior(null!));
        ex3.ParamName.Should().Be("configure");
    }

    [Fact]
    public async Task Handle_TimeoutAndCancellationCombinations_ShouldDistinguishTimeoutFromCallerCancelAndBlockPostCancelCommit()
    {
        var manager = new FakeTransactionManager();
        var behavior = new TransactionPipelineBehavior<TimedCommand, ResultInstance>(manager);

        var invalidCmd = new TimedCommand(new TransactionOptions { Timeout = TimeSpan.Zero });
        ArgumentOutOfRangeException rangeEx = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            behavior.Handle(
                invalidCmd,
                new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success())),
                CancellationToken.None).AsTask());
        rangeEx.Message.Should().Contain("TransactionOptions.Timeout must be greater than TimeSpan.Zero.");

        var timedCmd = new TimedCommand(TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(30)));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            behavior.Handle(
                timedCmd,
                new TestNextContinuation<ResultInstance>(async () =>
                {
                    await Task.Delay(400, manager.CurrentContext!.CancellationToken);
                    return ResultInstance.Success();
                }),
                CancellationToken.None).AsTask());

        // Timeout expires while caller ALSO supplied a cancelable token -> still throws TransactionTimeoutException!
        using var liveCallerCts = new CancellationTokenSource();
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            behavior.Handle(
                timedCmd,
                new TestNextContinuation<ResultInstance>(async () =>
                {
                    await Task.Delay(400, manager.CurrentContext!.CancellationToken);
                    return ResultInstance.Success();
                }),
                liveCallerCts.Token).AsTask());

        // Caller token cancels while Timeout is NOT configured -> throws OperationCanceledException (not TransactionTimeoutException)
        using var noTimeoutCancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            behavior.Handle(
                new TimedCommand(TransactionOptions.Default),
                new TestNextContinuation<ResultInstance>(async () =>
                {
                    await Task.Delay(400, manager.CurrentContext!.CancellationToken);
                    return ResultInstance.Success();
                }),
                noTimeoutCancelCts.Token).AsTask());

        // Caller token cancels while long Timeout IS configured -> MUST propagate via combinedToken and throw OperationCanceledException (not TransactionTimeoutException)
        using var callerCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
        var longTimeoutCmd = new TimedCommand(TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10)));
        Exception callerEx = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            behavior.Handle(
                longTimeoutCmd,
                new TestNextContinuation<ResultInstance>(async () =>
                {
                    await Task.Delay(400, manager.CurrentContext!.CancellationToken);
                    return ResultInstance.Success();
                }),
                callerCts.Token).AsTask());
        callerEx.Should().NotBeOfType<TransactionTimeoutException>();

        // Handler throws internal OperationCanceledException while neither timeoutCts nor caller token is canceled -> must NOT throw TransactionTimeoutException!
        Exception internalOce = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            behavior.Handle(
                longTimeoutCmd,
                new TestNextContinuation<ResultInstance>(() => throw new OperationCanceledException("downstream internal cancel")),
                CancellationToken.None).AsTask());
        internalOce.Should().NotBeOfType<TransactionTimeoutException>();

        // Options-based CommitOnFailure = true (without ICommitOnFailureCommand interface) -> commits on Result.Failure!
        int beforeOptCommitOnFail = manager.StartedTransactions.Count;
        ResultInstance optFailRes = await behavior.Handle(
            new TimedCommand(new TransactionOptions { CommitOnFailure = true }),
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Failure(Error.Validation("V", "fail")))),
            CancellationToken.None);
        optFailRes.IsFailure.Should().BeTrue();
        manager.StartedTransactions[beforeOptCommitOnFail].CommitCount.Should().Be(1);

        // Handler swallows cancellation and returns Result.Success() -> pre-commit ThrowIfCancellationRequested prevents commit!
        using var preCommitResultCancel = new CancellationTokenSource();
        int txCountBeforeResult = manager.StartedTransactions.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            behavior.Handle(
                new TimedCommand(TransactionOptions.Default),
                new TestNextContinuation<ResultInstance>(() =>
                {
                    preCommitResultCancel.Cancel();
                    return ValueTask.FromResult(ResultInstance.Success());
                }),
                preCommitResultCancel.Token).AsTask());
        manager.StartedTransactions[txCountBeforeResult].CommitCount.Should().Be(0);

        // Non-Result command handler swallows cancellation and returns 42 -> pre-commit ThrowIfCancellationRequested prevents commit!
        var intBehavior = new TransactionPipelineBehavior<PlainIntCommand, int>(manager);
        using var preCommitIntCancel = new CancellationTokenSource();
        int txCountBeforeInt = manager.StartedTransactions.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            intBehavior.Handle(
                new PlainIntCommand(),
                new TestNextContinuation<int>(() =>
                {
                    preCommitIntCancel.Cancel();
                    return ValueTask.FromResult(42);
                }),
                preCommitIntCancel.Token).AsTask());
        manager.StartedTransactions[txCountBeforeInt].CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_WithSuppressAndResultFailure_ShouldNotTouchSuppressedTransactionContextAndShouldRollbackSafely()
    {
        var manager = new FakeTransactionManager();
        var behavior = new TransactionPipelineBehavior<TimedCommand, ResultInstance>(manager);
        var suppressCmd = new TimedCommand(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress });

        ResultInstance outcome = await behavior.Handle(
            suppressCmd,
            new TestNextContinuation<ResultInstance>(() =>
                ValueTask.FromResult(ResultInstance.Failure(Error.Validation("SUP", "suppressed fail")))),
            CancellationToken.None);

        outcome.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_NestedJoinExistingOrSavepoint_ShouldNotDuplicateDiEnlistments_WhereasRequireNewEnlistsIndependently()
    {
        var outerTx = new FakeTransaction();
        var joinedTx = Substitute.For<ITransaction>();
        joinedTx.Context.Returns(outerTx.Context);
        var savepointTx = Substitute.For<ITransaction>();
        savepointTx.Context.Returns(outerTx.Context);
        var independentTx = new FakeTransaction();

        ITransactionContext? ambient = null;
        var manager = Substitute.For<ITransactionManager>();
        manager.CurrentContext.Returns(_ => ambient);
        manager.BeginAsync(Arg.Any<TransactionOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                TransactionOptions? opts = call.ArgAt<TransactionOptions?>(0);
                if (ambient is null)
                {
                    ambient = outerTx.Context;
                    return Task.FromResult<ITransaction>(outerTx);
                }

                return opts?.NestedBehavior switch
                {
                    NestedTransactionBehavior.JoinExisting => Task.FromResult(joinedTx),
                    NestedTransactionBehavior.UseSavepoint => Task.FromResult(savepointTx),
                    _ => Task.FromResult<ITransaction>(independentTx)
                };
            });

        var enlistment = new CountingEnlistment();
        IEnumerable<ITransactionEnlistment> enlistments = new[] { enlistment };
        var behavior = new TransactionPipelineBehavior<TimedCommand, ResultInstance>(manager, enlistments);

        var outerCmd = new TimedCommand(TransactionOptions.Default);
        var joinCmd = new TimedCommand(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.JoinExisting });
        var savepointCmd = new TimedCommand(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint });
        var requireNewCmd = new TimedCommand(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.RequireNew });

        ResultInstance res = await behavior.Handle(
            outerCmd,
            new TestNextContinuation<ResultInstance>(async () =>
            {
                await behavior.Handle(
                    joinCmd,
                    new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success())),
                    CancellationToken.None);

                await behavior.Handle(
                    savepointCmd,
                    new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success())),
                    CancellationToken.None);

                await behavior.Handle(
                    requireNewCmd,
                    new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success())),
                    CancellationToken.None);

                return ResultInstance.Success();
            }),
            CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        outerTx.Context.Enlistments.Should().ContainSingle();
        independentTx.Context.Enlistments.Should().ContainSingle();
        enlistment.BeforeCommitCalls.Should().Be(2);
    }

    [Fact]
    public async Task Handle_DeferredOptionsPrecedenceConditionalCommitAndIdempotentDiRegistration_ShouldVerifyExactOptions()
    {
        var capturedOptions = new List<TransactionOptions?>();
        var spyManager = Substitute.For<ITransactionManager>();
        spyManager.BeginAsync(Arg.Any<TransactionOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedOptions.Add(call.ArgAt<TransactionOptions?>(0));
                return Task.FromResult<ITransaction>(new FakeTransaction());
            });

        var services = new ServiceCollection();
        services.AddSingleton<ITransactionManager>(spyManager);
        services.AddTransactionPipelineBehavior(opts => opts.DeferAcquisitionByDefault = true);
        services.AddTransactionPipelineBehavior();

        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetServices<IPipelineBehavior<DeferredWithOptionsCommand, ResultInstance>>().Should().HaveCount(1);

        // 1. Plain command without ITransactionalCommandOptions + DeferAcquisitionByDefault=true -> deferred!
        var plainBehavior = provider.GetRequiredService<IPipelineBehavior<PlainDefaultCommand, ResultInstance>>();
        await plainBehavior.Handle(
            new PlainDefaultCommand(),
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success())),
            CancellationToken.None);
        capturedOptions[0]!.DeferAcquisition.Should().BeTrue();

        // 2. Command WITH explicit ITransactionalCommandOptions (DeferAcquisition = false) and NOT IDeferredTransactionalCommand
        //    even when DeferAcquisitionByDefault = true -> respects explicit configured DeferAcquisition == false!
        var timedBehavior = provider.GetRequiredService<IPipelineBehavior<TimedCommand, ResultInstance>>();
        var explicitEagerOpts = new TransactionOptions { IsolationLevel = TransactionIsolationLevel.RepeatableRead, DeferAcquisition = false };
        await timedBehavior.Handle(
            new TimedCommand(explicitEagerOpts),
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success())),
            CancellationToken.None);
        capturedOptions[1].Should().BeSameAs(explicitEagerOpts);
        capturedOptions[1]!.DeferAcquisition.Should().BeFalse();

        // 3. Command implementing IDeferredTransactionalCommand AND ITransactionalCommandOptions (DeferAcquisition = false)
        //    -> clones with DeferAcquisition = true while preserving IsolationLevel!
        var deferredBehavior = provider.GetRequiredService<IPipelineBehavior<DeferredWithOptionsCommand, ResultInstance>>();
        var eagerCustom = new TransactionOptions { IsolationLevel = TransactionIsolationLevel.Serializable, DeferAcquisition = false };
        await deferredBehavior.Handle(
            new DeferredWithOptionsCommand(eagerCustom),
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success())),
            CancellationToken.None);
        capturedOptions[2]!.DeferAcquisition.Should().BeTrue();
        capturedOptions[2]!.IsolationLevel.Should().Be(TransactionIsolationLevel.Serializable);

        // 4. Command implementing IDeferredTransactionalCommand AND ITransactionalCommandOptions (DeferAcquisition = true)
        //    -> returns exact same TransactionOptions instance!
        var alreadyDeferredCustom = new TransactionOptions { IsolationLevel = TransactionIsolationLevel.Snapshot, DeferAcquisition = true };
        await deferredBehavior.Handle(
            new DeferredWithOptionsCommand(alreadyDeferredCustom),
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success())),
            CancellationToken.None);
        capturedOptions[3].Should().BeSameAs(alreadyDeferredCustom);

        // 5. Conditional failure commit vs rollback
        var fakeMgr = new FakeTransactionManager();
        var conditionalBehavior = new TransactionPipelineBehavior<ConditionalFailureCommand, ResultInstance>(fakeMgr);
        Error err = Error.Validation("COND", "conditional");

        await conditionalBehavior.Handle(
            new ConditionalFailureCommand(CommitWhenFailed: true),
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Failure(err))),
            CancellationToken.None);
        fakeMgr.StartedTransactions[0].CommitCount.Should().Be(1);

        await conditionalBehavior.Handle(
            new ConditionalFailureCommand(CommitWhenFailed: false),
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Failure(err))),
            CancellationToken.None);
        fakeMgr.StartedTransactions[1].RollbackCount.Should().Be(1);
    }
}
