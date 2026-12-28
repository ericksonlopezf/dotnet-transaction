// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using EricksonLopez.Transaction.Exceptions;
using EricksonLopez.Transaction.Result;
using EricksonLopez.Transaction.Testing;
using Xunit;
using ResultInstance = EricksonLopez.Result.Result;

namespace EricksonLopez.Transaction.Result.Tests;

public sealed class ResultSuppressAndCommitOnFailureTests
{
    [Fact]
    public async Task ExecuteResultAsync_Parameterless_WithSuppress_ShouldSucceedAndSuspendAmbientContextOnBothSuccessAndFailure()
    {
        var manager = new FakeTransactionManager();
        var suppressOptions = new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress };

        await manager.ExecuteResultAsync(async outerCtx =>
        {
            manager.CurrentContext.Should().BeSameAs(outerCtx);

            ResultInstance ok = await manager.ExecuteResultAsync(() =>
            {
                manager.CurrentContext.Should().BeNull();
                return Task.FromResult(ResultInstance.Success());
            }, suppressOptions);
            ok.IsSuccess.Should().BeTrue();

            ResultInstance fail = await manager.ExecuteResultAsync(() =>
            {
                manager.CurrentContext.Should().BeNull();
                return Task.FromResult(ResultInstance.Failure(Error.Validation("VAL", "failed")));
            }, suppressOptions);
            fail.IsFailure.Should().BeTrue();

            Result<int> typedOk = await manager.ExecuteResultAsync(() =>
            {
                manager.CurrentContext.Should().BeNull();
                return Task.FromResult(Result<int>.Success(77));
            }, suppressOptions);
            typedOk.IsSuccess.Should().BeTrue();
            typedOk.Value.Should().Be(77);

            Result<int> typedFail = await manager.ExecuteResultAsync(() =>
            {
                manager.CurrentContext.Should().BeNull();
                return Task.FromResult(Result<int>.Failure(Error.Conflict("CNF", "conflict")));
            }, suppressOptions);
            typedFail.IsFailure.Should().BeTrue();

            manager.CurrentContext.Should().BeSameAs(outerCtx);
            return ResultInstance.Success();
        });
    }

    [Fact]
    public async Task ExecuteResultAsync_WithContext_AndSuppress_ShouldFailFastWithExactOverloadHint()
    {
        var manager = new FakeTransactionManager();
        var suppressOptions = new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress };
        bool invoked = false;

        Func<Task> untypedAct = () => manager.ExecuteResultAsync(_ =>
        {
            invoked = true;
            return Task.FromResult(ResultInstance.Success());
        }, suppressOptions);

        Func<Task> typedAct = () => manager.ExecuteResultAsync(_ =>
        {
            invoked = true;
            return Task.FromResult(Result<int>.Success(1));
        }, suppressOptions);

        await untypedAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Use ExecuteResultAsync(Func<Task<Result>>) instead*");
        await typedAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Use ExecuteResultAsync(Func<Task<Result<TValue>>>) instead*");
        invoked.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteResultAsync_CommitOnFailure_ShouldCommitUnlessMarkedRollbackOnlyAcrossAllOverloads()
    {
        var manager = new FakeTransactionManager();
        var commitOnFailOptions = new TransactionOptions { CommitOnFailure = true };
        Error err = Error.Validation("AUDIT_RECORDED", "Functional failure with durable audit");

        ResultInstance untypedResult = await manager.ExecuteResultAsync(
            _ => Task.FromResult(ResultInstance.Failure(err)),
            commitOnFailOptions);
        untypedResult.IsFailure.Should().BeTrue();
        manager.StartedTransactions[0].CommitCount.Should().Be(1);
        manager.StartedTransactions[0].RollbackCount.Should().Be(0);

        Result<string> typedResult = await manager.ExecuteResultAsync(
            _ => Task.FromResult(Result<string>.Failure(err)),
            commitOnFailOptions);
        typedResult.IsFailure.Should().BeTrue();
        manager.StartedTransactions[1].CommitCount.Should().Be(1);
        manager.StartedTransactions[1].RollbackCount.Should().Be(0);

        ResultInstance poisonedResult = await manager.ExecuteResultAsync(ctx =>
        {
            ctx.SetRollbackOnly("poisoned");
            return Task.FromResult(ResultInstance.Failure(err));
        }, commitOnFailOptions);
        poisonedResult.IsFailure.Should().BeTrue();
        manager.StartedTransactions[2].CommitCount.Should().Be(0);
        manager.StartedTransactions[2].RollbackCount.Should().Be(1);

        // Parameterless overload with CommitOnFailure=true AND ambient SetRollbackOnly -> MUST roll back!
        ResultInstance poisonedParameterless = await manager.ExecuteResultAsync(() =>
        {
            manager.CurrentContext!.SetRollbackOnly("poisoned-parameterless");
            return Task.FromResult(ResultInstance.Failure(err));
        }, commitOnFailOptions);
        poisonedParameterless.IsFailure.Should().BeTrue();
        manager.StartedTransactions[3].CommitCount.Should().Be(0);
        manager.StartedTransactions[3].RollbackCount.Should().Be(1);

        // Parameterless overloads with CommitOnFailure (both normal and Suppress)
        (await manager.ExecuteResultAsync(() => Task.FromResult(ResultInstance.Failure(err)), commitOnFailOptions)).IsFailure.Should().BeTrue();
        manager.StartedTransactions[4].CommitCount.Should().Be(1);
        (await manager.ExecuteResultAsync(() => Task.FromResult(Result<int>.Failure(err)), commitOnFailOptions)).IsFailure.Should().BeTrue();
        manager.StartedTransactions[5].CommitCount.Should().Be(1);

        var suppressCommitOnFail = new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress, CommitOnFailure = true };
        (await manager.ExecuteResultAsync(() => Task.FromResult(ResultInstance.Failure(err)), suppressCommitOnFail)).IsFailure.Should().BeTrue();
        (await manager.ExecuteResultAsync(() => Task.FromResult(Result<int>.Failure(err)), suppressCommitOnFail)).IsFailure.Should().BeTrue();

        var infiniteTimeout = new TransactionOptions { Timeout = Timeout.InfiniteTimeSpan };
        (await manager.ExecuteResultAsync(() => Task.FromResult(ResultInstance.Success()), infiniteTimeout)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteResultAsync_TimeoutAndCancellationCombinations_ShouldDistinguishTimeoutFromCallerCancelAndBlockPostCancelCommit()
    {
        var manager = new FakeTransactionManager();
        var invalidTimeout = new TransactionOptions { Timeout = TimeSpan.Zero };

        ArgumentOutOfRangeException zeroEx = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            manager.ExecuteResultAsync(() => Task.FromResult(ResultInstance.Success()), invalidTimeout));
        zeroEx.Message.Should().Contain("TransactionOptions.Timeout must be greater than TimeSpan.Zero.");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            manager.ExecuteResultAsync(() => Task.FromResult(Result<int>.Success(1)), new TransactionOptions { Timeout = TimeSpan.FromMilliseconds(-5) }));

        var shortTimeout = TransactionOptions.WithTimeout(TimeSpan.FromMilliseconds(25));
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            manager.ExecuteResultAsync(async ctx =>
            {
                await Task.Delay(500, ctx.CancellationToken);
                return Result<int>.Success(1);
            }, shortTimeout));

        // Timeout expires while caller ALSO supplied a cancelable token -> still throws TransactionTimeoutException!
        using var liveCallerCts = new CancellationTokenSource();
        await Assert.ThrowsAsync<TransactionTimeoutException>(() =>
            manager.ExecuteResultAsync(async ctx =>
            {
                await Task.Delay(500, ctx.CancellationToken);
                return ResultInstance.Success();
            }, shortTimeout, liveCallerCts.Token));

        // Caller cancels while no Timeout is set -> OperationCanceledException
        using var callerOnlyCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.ExecuteResultAsync(async ctx =>
            {
                await Task.Delay(500, ctx.CancellationToken);
                return ResultInstance.Success();
            }, TransactionOptions.Default, callerOnlyCts.Token));

        // Caller cancels while long Timeout IS set -> OperationCanceledException (not TransactionTimeoutException)
        using var callerBeatsTimeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        Exception callerEx = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.ExecuteResultAsync(async ctx =>
            {
                await Task.Delay(500, ctx.CancellationToken);
                return ResultInstance.Success();
            }, TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10)), callerBeatsTimeoutCts.Token));
        callerEx.Should().NotBeOfType<TransactionTimeoutException>();

        // Delegate swallows cancellation and returns Result.Success -> ThrowIfCancellationRequested blocks CommitAsync!
        using var preCommitCancel = new CancellationTokenSource();
        int beforeIdx = manager.StartedTransactions.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.ExecuteResultAsync(_ =>
            {
                preCommitCancel.Cancel();
                return Task.FromResult(ResultInstance.Success());
            }, TransactionOptions.Default, preCommitCancel.Token));
        manager.StartedTransactions[beforeIdx].CommitCount.Should().Be(0);
    }
}
