// Copyright © Erickson Lopez. MIT License.
using System;
using AwesomeAssertions;
using EricksonLopez.Transaction.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.Transaction.MySql.Tests;

public sealed class MySqlForensicRegressionTests
{
    [Fact]
    public void IsTransient_WhenAmbiguousCommitOrPostCommit_ShouldAlwaysReturnFalse()
    {
        var transientInner = new TimeoutException("Socket read timeout");

        var ambiguous = new TransactionCommitException("Ambiguous MySQL commit", transientInner, isAmbiguous: true);
        MySqlErrorClassifier.IsTransient(ambiguous).Should().BeFalse();
        MySqlErrorClassifier.IsTransient(new InvalidOperationException("wrapped", ambiguous)).Should().BeFalse();

        var nonAmbiguous = new TransactionCommitException("Pre-commit failure", transientInner, isAmbiguous: false);
        MySqlErrorClassifier.IsTransient(nonAmbiguous).Should().BeTrue();

        var postCommit = new TransactionPostCommitException("Post-commit failed", transientInner);
        MySqlErrorClassifier.IsTransient(postCommit).Should().BeFalse();

        var aggregateAmbiguous = new AggregateException(transientInner, ambiguous);
        MySqlErrorClassifier.IsTransient(aggregateAmbiguous).Should().BeFalse();

        var aggregateBenign = new AggregateException(new InvalidOperationException("a"), new ArgumentException("b"));
        MySqlErrorClassifier.IsTransient(aggregateBenign).Should().BeFalse();
    }

    [Fact]
    public async System.Threading.Tasks.Task AddMySqlTransaction_ShouldRegisterFullServiceGraph()
    {
        var services = new ServiceCollection();
        services.AddMySqlTransaction("Server=localhost;Port=3306;Database=TestDb;Uid=root;Pwd=secret;");

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Should().BeOfType<MySqlConnectionFactory>();
        scope.ServiceProvider.GetRequiredService<ITransactionManager>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
    }
}
