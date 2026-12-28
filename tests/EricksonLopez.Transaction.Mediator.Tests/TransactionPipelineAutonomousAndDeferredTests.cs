// Copyright © Erickson Lopez. MIT License.
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Mediator;
using EricksonLopez.Result;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;
using ResultInstance = EricksonLopez.Result.Result;

namespace EricksonLopez.Transaction.Mediator.Tests;

public sealed class TransactionPipelineAutonomousAndDeferredTests
{
    private readonly ITransactionManager _transactionManager = Substitute.For<ITransactionManager>();
    private readonly ITransaction _transaction = Substitute.For<ITransaction>();
    private readonly ITransactionContext _context = Substitute.For<ITransactionContext>();

    public TransactionPipelineAutonomousAndDeferredTests()
    {
        _transaction.Context.Returns(_context);
        _transactionManager.BeginAsync(Arg.Any<TransactionOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(_transaction));
    }

    [Fact]
    public async Task Handle_NonAutoTransactionalCommand_SkipsAutomaticTransactionCompletely()
    {
        var behavior = new TransactionPipelineBehavior<TestNonAutoTransactionalCommand, ResultInstance>(_transactionManager);
        var request = new TestNonAutoTransactionalCommand("RegisterWithHibpAndArgon2id");
        var next = new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success()));

        TransactionPipelineBehavior<TestNonAutoTransactionalCommand, ResultInstance>.IsTransactionalRequest(request)
            .Should().BeFalse();

        var result = await behavior.Handle(request, next, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await _transactionManager.DidNotReceive().BeginAsync(Arg.Any<TransactionOptions?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_DeferredTransactionalCommand_BeginsWithDeferAcquisitionTrue()
    {
        var behavior = new TransactionPipelineBehavior<TestDeferredTransactionalCommand, ResultInstance>(_transactionManager);
        var request = new TestDeferredTransactionalCommand("DeferredLogin");
        var next = new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success()));

        var result = await behavior.Handle(request, next, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await _transactionManager.Received(1).BeginAsync(
            Arg.Is<TransactionOptions?>(o => o != null && o.DeferAcquisition),
            Arg.Any<CancellationToken>());
        await _transaction.Received(1).CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_PipelineDeferAcquisitionByDefault_AppliesDeferredOptionsToStandardCommands()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_transactionManager);
        services.AddTransactionPipelineBehavior(opts => opts.DeferAcquisitionByDefault = true);

        using ServiceProvider provider = services.BuildServiceProvider();
        var behavior = provider.GetRequiredService<IPipelineBehavior<TestTransactionalCommand, ResultInstance>>();
        var next = new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(ResultInstance.Success()));

        var result = await behavior.Handle(new TestTransactionalCommand("StandardCmd"), next, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await _transactionManager.Received(1).BeginAsync(
            Arg.Is<TransactionOptions?>(o => o != null && o.DeferAcquisition),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_CommitOnFailureCommand_CommitsWhenFunctionalFailureReturned_UnlessRollbackOnly()
    {
        var behavior = new TransactionPipelineBehavior<TestCommitOnFailureCommand, ResultInstance>(_transactionManager);
        var request = new TestCommitOnFailureCommand("LoginAttemptWithLockout");
        var failure = ResultInstance.Failure(Error.Unauthorized("Auth.InvalidCredentials", "Invalid credentials."));
        var next = new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(failure));

        var result = await behavior.Handle(request, next, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        await _transaction.Received(1).CommitAsync(Arg.Any<CancellationToken>());
        await _transaction.DidNotReceive().RollbackAsync(Arg.Any<CancellationToken>());

        // Now mark context rollback-only: CommitOnFailure MUST respect IsRollbackOnly and roll back!
        _transaction.ClearReceivedCalls();
        _context.IsRollbackOnly.Returns(true);

        var rollbackResult = await behavior.Handle(request, next, CancellationToken.None);

        rollbackResult.IsFailure.Should().BeTrue();
        await _transaction.Received(1).RollbackAsync(Arg.Any<CancellationToken>());
        await _transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ConditionalCommitCommand_CommitsOnTokenTheftFailure_AndRollsBackOnValidationFailure()
    {
        var behavior = new TransactionPipelineBehavior<TestConditionalCommitCommand, ResultInstance>(_transactionManager);
        var request = new TestConditionalCommitCommand("RefreshToken");

        var theftFailure = ResultInstance.Failure(Error.Unauthorized("Auth.TokenTheftDetected", "Token family revoked."));
        var theftResult = await behavior.Handle(
            request,
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(theftFailure)),
            CancellationToken.None);

        theftResult.IsFailure.Should().BeTrue();
        await _transaction.Received(1).CommitAsync(Arg.Any<CancellationToken>());
        await _transaction.DidNotReceive().RollbackAsync(Arg.Any<CancellationToken>());

        _transaction.ClearReceivedCalls();

        var validationFailure = ResultInstance.Failure(Error.Validation("Auth.EmptyToken", "Refresh token is required."));
        var validationResult = await behavior.Handle(
            request,
            new TestNextContinuation<ResultInstance>(() => ValueTask.FromResult(validationFailure)),
            CancellationToken.None);

        validationResult.IsFailure.Should().BeTrue();
        await _transaction.Received(1).RollbackAsync(Arg.Any<CancellationToken>());
        await _transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }
}
