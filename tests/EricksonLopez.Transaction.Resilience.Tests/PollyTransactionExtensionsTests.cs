// Copyright © Erickson Lopez. MIT License.

using System;
using EricksonLopez.Transaction.Exceptions;
using EricksonLopez.Transaction.Resilience;
using Polly;
using Xunit;

namespace EricksonLopez.Transaction.Resilience.Tests;

public sealed class PollyTransactionExtensionsTests
{
    [Fact]
    public void HandleAmbiguousCommit_WithNullPolicyBuilder_ThrowsArgumentNullException()
    {
        // Arrange
        PolicyBuilder builder = null!;

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() => builder.HandleAmbiguousCommit());
    }

    [Fact]
    public void HandleAmbiguousCommit_Parameterless_CreatesPolicyBuilderHandlingAmbiguousException()
    {
        // Act
        var builder = PollyTransactionExtensions.HandleAmbiguousCommit();

        // Assert
        Assert.NotNull(builder);
        var policy = builder.Retry(1);
        var ambiguousEx = new TransactionCommitException("Commit failed ambiguously", isAmbiguous: true);

        var executed = false;
        policy.Execute(() =>
        {
            if (!executed)
            {
                executed = true;
                throw ambiguousEx;
            }
        });

        Assert.True(executed);
    }

    [Fact]
    public void HandleAmbiguousCommit_Parameterless_DoesNotHandleNonAmbiguousException()
    {
        // Act
        var builder = PollyTransactionExtensions.HandleAmbiguousCommit();
        var policy = builder.Retry(1);
        var nonAmbiguousEx = new TransactionCommitException("Direct commit failed", isAmbiguous: false);

        // Assert
        Assert.Throws<TransactionCommitException>(() =>
        {
            policy.Execute(() => throw nonAmbiguousEx);
        });
    }

    [Fact]
    public void HandleAmbiguousCommit_ExtendedPolicyBuilder_ChainsHandlingAmbiguousException()
    {
        // Arrange
        var baseBuilder = Policy.Handle<InvalidOperationException>();

        // Act
        var chainedBuilder = baseBuilder.HandleAmbiguousCommit();

        // Assert
        Assert.NotNull(chainedBuilder);
        var policy = chainedBuilder.Retry(1);
        var ambiguousEx = new TransactionCommitException("Commit failed ambiguously", isAmbiguous: true);

        var executed = false;
        policy.Execute(() =>
        {
            if (!executed)
            {
                executed = true;
                throw ambiguousEx;
            }
        });

        Assert.True(executed);
    }

    [Fact]
    public void HandleAmbiguousCommit_ExtendedPolicyBuilder_DoesNotHandleNonAmbiguousException()
    {
        // Arrange
        var baseBuilder = Policy.Handle<InvalidOperationException>();

        // Act
        var chainedBuilder = baseBuilder.HandleAmbiguousCommit();
        var policy = chainedBuilder.Retry(1);
        var nonAmbiguousEx = new TransactionCommitException("Direct commit failed", isAmbiguous: false);

        // Assert
        Assert.Throws<TransactionCommitException>(() =>
        {
            policy.Execute(() => throw nonAmbiguousEx);
        });
    }

    [Fact]
    public async System.Threading.Tasks.Task HandleAmbiguousCommit_PollyV8PredicateBuilder_HandlesOnlyAmbiguousCommits()
    {
        PredicateBuilder nullBuilder = null!;
        Assert.Throws<ArgumentNullException>(() => nullBuilder.HandleAmbiguousCommit());

        PredicateBuilder<int> nullTypedBuilder = null!;
        Assert.Throws<ArgumentNullException>(() => nullTypedBuilder.HandleAmbiguousCommit());

        var untypedPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new Polly.Retry.RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().HandleAmbiguousCommit(),
                MaxRetryAttempts = 1,
                Delay = TimeSpan.Zero
            })
            .Build();

        int attempts = 0;
        await untypedPipeline.ExecuteAsync(_ =>
        {
            attempts++;
            if (attempts == 1)
            {
                throw new TransactionCommitException("Ambiguous", isAmbiguous: true);
            }

            return System.Threading.Tasks.ValueTask.CompletedTask;
        });
        Assert.Equal(2, attempts);

        await Assert.ThrowsAsync<TransactionCommitException>(async () =>
        {
            await untypedPipeline.ExecuteAsync(_ => throw new TransactionCommitException("Not ambiguous", isAmbiguous: false));
        });

        var typedPipeline = new ResiliencePipelineBuilder<int>()
            .AddRetry(new Polly.Retry.RetryStrategyOptions<int>
            {
                ShouldHandle = new PredicateBuilder<int>().HandleAmbiguousCommit(),
                MaxRetryAttempts = 1,
                Delay = TimeSpan.Zero
            })
            .Build();

        int typedAttempts = 0;
        int result = await typedPipeline.ExecuteAsync(_ =>
        {
            typedAttempts++;
            if (typedAttempts == 1)
            {
                throw new TransactionCommitException("Ambiguous", isAmbiguous: true);
            }

            return System.Threading.Tasks.ValueTask.FromResult(42);
        });
        Assert.Equal(42, result);
        Assert.Equal(2, typedAttempts);

        await Assert.ThrowsAsync<TransactionCommitException>(async () =>
        {
            await typedPipeline.ExecuteAsync(
                (Func<System.Threading.CancellationToken, System.Threading.Tasks.ValueTask<int>>)(_ =>
                    throw new TransactionCommitException("Typed not ambiguous", isAmbiguous: false)));
        });

        _ = new PredicateBuilder().HandleAmbiguousCommit();
        _ = new PredicateBuilder<int>().HandleAmbiguousCommit();
    }
}
