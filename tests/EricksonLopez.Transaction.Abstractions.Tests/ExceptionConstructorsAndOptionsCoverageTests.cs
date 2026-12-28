// Copyright © Erickson Lopez. MIT License.
using System;
using AwesomeAssertions;
using EricksonLopez.Transaction.Exceptions;
using Xunit;

namespace EricksonLopez.Transaction.Abstractions.Tests;

public sealed class ExceptionConstructorsAndOptionsCoverageTests
{
    [Fact]
    public void TransactionException_AllConstructors_ShouldPreserveMessageAndInnerException()
    {
        var defaultEx = new TransactionException();
        defaultEx.Message.Should().NotBeNullOrWhiteSpace();
        defaultEx.InnerException.Should().BeNull();

        var messageEx = new TransactionException("base failure");
        messageEx.Message.Should().Be("base failure");
        messageEx.InnerException.Should().BeNull();

        var inner = new InvalidOperationException("root");
        var wrappedEx = new TransactionException("wrapped failure", inner);
        wrappedEx.Message.Should().Be("wrapped failure");
        wrappedEx.InnerException.Should().BeSameAs(inner);
    }

    [Fact]
    public void DerivedTransactionExceptions_AllConstructors_ShouldPreserveContracts()
    {
        var inner = new InvalidOperationException("driver error");

        var commitDefault = new TransactionCommitException("commit failed");
        commitDefault.Message.Should().Be("commit failed");
        commitDefault.IsAmbiguous.Should().BeFalse();

        var commitAmbiguous = new TransactionCommitException("commit uncertain", inner, isAmbiguous: true);
        commitAmbiguous.Message.Should().Be("commit uncertain");
        commitAmbiguous.InnerException.Should().BeSameAs(inner);
        commitAmbiguous.IsAmbiguous.Should().BeTrue();

        var postCommitMsg = new TransactionPostCommitException("hook failed");
        postCommitMsg.Message.Should().Be("hook failed");
        postCommitMsg.InnerException.Should().BeNull();

        var postCommitInner = new TransactionPostCommitException("hook failed with inner", inner);
        postCommitInner.Message.Should().Be("hook failed with inner");
        postCommitInner.InnerException.Should().BeSameAs(inner);

        var rollbackMsg = new TransactionRollbackException("rollback failed");
        rollbackMsg.Message.Should().Be("rollback failed");
        rollbackMsg.InnerException.Should().BeNull();

        var rollbackInner = new TransactionRollbackException("rollback failed with inner", inner);
        rollbackInner.Message.Should().Be("rollback failed with inner");
        rollbackInner.InnerException.Should().BeSameAs(inner);

        var stateEx = new TransactionStateException(TransactionState.Committed, "Rollback");
        stateEx.ActualState.Should().Be(TransactionState.Committed);
        stateEx.AttemptedOperation.Should().Be("Rollback");
        stateEx.Message.Should().Contain("Rollback").And.Contain("Committed");

        var stateInnerEx = new TransactionStateException("custom state error", inner);
        stateInnerEx.Message.Should().Be("custom state error");
        stateInnerEx.InnerException.Should().BeSameAs(inner);
        stateInnerEx.AttemptedOperation.Should().BeNull();

        var timeout = TimeSpan.FromMilliseconds(250);
        var timeoutEx = new TransactionTimeoutException(timeout);
        timeoutEx.Timeout.Should().Be(timeout);
        timeoutEx.Message.Should().Contain("250");

        var timeoutInnerEx = new TransactionTimeoutException("custom timeout", inner, timeout);
        timeoutInnerEx.Message.Should().Be("custom timeout");
        timeoutInnerEx.InnerException.Should().BeSameAs(inner);
        timeoutInnerEx.Timeout.Should().Be(timeout);
    }

    [Fact]
    public void TransactionOptions_FactoryPropertiesAndDefaults_ShouldRespectInvariants()
    {
        TransactionOptions.Default.IsolationLevel.Should().Be(TransactionIsolationLevel.ReadCommitted);
        TransactionOptions.Default.NestedBehavior.Should().Be(NestedTransactionBehavior.UseSavepoint);
        TransactionOptions.Default.OwnsConnection.Should().BeTrue();
        TransactionOptions.Default.DeferAcquisition.Should().BeFalse();
        TransactionOptions.Default.CommitOnFailure.Should().BeFalse();
        TransactionOptions.Default.ReadOnly.Should().BeFalse();
        TransactionOptions.Default.SanitizeTelemetryMetadata.Should().BeFalse();
        TransactionOptions.Default.Timeout.Should().BeNull();
        TransactionOptions.Default.TransactionName.Should().BeNull();

        TransactionOptions serializable = TransactionOptions.Serializable;
        serializable.IsolationLevel.Should().Be(TransactionIsolationLevel.Serializable);

        TransactionOptions readOnly = TransactionOptions.ReadOnlyMode;
        readOnly.ReadOnly.Should().BeTrue();

        TransactionOptions deferred = TransactionOptions.Deferred;
        deferred.DeferAcquisition.Should().BeTrue();
        deferred.OwnsConnection.Should().BeTrue();

        TransactionOptions autonomous = TransactionOptions.Autonomous;
        autonomous.NestedBehavior.Should().Be(NestedTransactionBehavior.RequireNew);
        autonomous.OwnsConnection.Should().BeTrue();
        autonomous.DeferAcquisition.Should().BeFalse();

        TransactionOptions timed = TransactionOptions.WithTimeout(TimeSpan.FromSeconds(5));
        timed.Timeout.Should().Be(TimeSpan.FromSeconds(5));

        TransactionOptions commitOnFail = TransactionOptions.Default with { CommitOnFailure = true, OwnsConnection = false };
        commitOnFail.CommitOnFailure.Should().BeTrue();
        commitOnFail.OwnsConnection.Should().BeFalse();
    }

    private sealed class MinimalDefaultEnlistment : ITransactionEnlistment
    {
    }

    [Fact]
    public async System.Threading.Tasks.Task ITransactionEnlistment_DefaultInterfaceMethods_ShouldCompleteCleanly()
    {
        ITransactionEnlistment enlistment = new MinimalDefaultEnlistment();
        await enlistment.BeforeCommitAsync(null!);
        await enlistment.AfterCommitAsync(null!);
        await enlistment.AfterRollbackAsync(null!);
        await enlistment.OnExceptionAsync(null!, new InvalidOperationException("test"));
    }
}
