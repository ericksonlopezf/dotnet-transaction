// Copyright © Erickson Lopez. MIT License.
using System;
using AwesomeAssertions;
using EricksonLopez.Transaction.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.Transaction.MariaDb.Tests;

public sealed class MariaDbForensicRegressionTests
{
    [Fact]
    public void IsTransient_WhenAmbiguousCommitOrPostCommit_ShouldAlwaysReturnFalse()
    {
        var transientInner = new TimeoutException("MariaDB network timeout");

        var ambiguous = new TransactionCommitException("Ambiguous MariaDB commit", transientInner, isAmbiguous: true);
        MariaDbErrorClassifier.IsTransient(ambiguous).Should().BeFalse();
        MariaDbErrorClassifier.IsTransient(new InvalidOperationException("wrapped", ambiguous)).Should().BeFalse();

        var nonAmbiguous = new TransactionCommitException("Pre-commit failure", transientInner, isAmbiguous: false);
        MariaDbErrorClassifier.IsTransient(nonAmbiguous).Should().BeTrue();

        var postCommit = new TransactionPostCommitException("Post-commit failed", transientInner);
        MariaDbErrorClassifier.IsTransient(postCommit).Should().BeFalse();

        var aggregateAmbiguous = new AggregateException(transientInner, ambiguous);
        MariaDbErrorClassifier.IsTransient(aggregateAmbiguous).Should().BeFalse();

        var aggregateBenign = new AggregateException(new InvalidOperationException("a"), new ArgumentException("b"));
        MariaDbErrorClassifier.IsTransient(aggregateBenign).Should().BeFalse();
    }

    [Fact]
    public async System.Threading.Tasks.Task AddMariaDbTransaction_ShouldRegisterFullServiceGraph()
    {
        var services = new ServiceCollection();
        services.AddMariaDbTransaction("Server=localhost;Port=3306;Database=TestDb;Uid=root;Pwd=secret;");

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Should().BeOfType<MariaDbConnectionFactory>();
        scope.ServiceProvider.GetRequiredService<ITransactionManager>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
    }
}
