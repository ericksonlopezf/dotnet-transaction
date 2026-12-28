// Copyright © Erickson Lopez. MIT License.
using System;
using AwesomeAssertions;
using EricksonLopez.Transaction.Exceptions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.Transaction.Sqlite.Tests;

public sealed class SqliteForensicRegressionTests
{
    [Fact]
    public void IsTransient_WhenAmbiguousCommitOrPostCommit_ShouldAlwaysReturnFalse()
    {
        var busyEx = new SqliteException("database is locked", 5);
        SqliteErrorClassifier.IsTransient(busyEx).Should().BeTrue();

        var ambiguous = new TransactionCommitException("Ambiguous SQLite commit", busyEx, isAmbiguous: true);
        SqliteErrorClassifier.IsTransient(ambiguous).Should().BeFalse();
        SqliteErrorClassifier.IsTransient(new InvalidOperationException("wrapped", ambiguous)).Should().BeFalse();

        var nonAmbiguous = new TransactionCommitException("Pre-commit failure", busyEx, isAmbiguous: false);
        SqliteErrorClassifier.IsTransient(nonAmbiguous).Should().BeTrue();

        var postCommit = new TransactionPostCommitException("Post-commit failed", new TimeoutException());
        SqliteErrorClassifier.IsTransient(postCommit).Should().BeFalse();

        var aggregateAmbiguous = new AggregateException(busyEx, ambiguous);
        SqliteErrorClassifier.IsTransient(aggregateAmbiguous).Should().BeFalse();

        var aggregateBenign = new AggregateException(new InvalidOperationException("a"), new ArgumentException("b"));
        SqliteErrorClassifier.IsTransient(aggregateBenign).Should().BeFalse();
    }

    [Fact]
    public async System.Threading.Tasks.Task AddSqliteTransaction_ShouldRegisterFullServiceGraph()
    {
        var services = new ServiceCollection();
        services.AddSqliteTransaction("Data Source=:memory:");

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Should().BeOfType<SqliteConnectionFactory>();
        scope.ServiceProvider.GetRequiredService<ITransactionManager>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
    }
}
