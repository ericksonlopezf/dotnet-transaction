// Copyright © Erickson Lopez. MIT License.
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using EricksonLopez.Transaction.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace EricksonLopez.Transaction.PostgreSql.Tests;

public sealed class PostgreSqlForensicRegressionTests
{
    private static PostgresException CreatePostgresException(string sqlState)
    {
        ConstructorInfo? ctor = typeof(PostgresException).GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            new[] { typeof(string), typeof(string), typeof(string), typeof(string) },
            null);

        if (ctor is not null)
        {
            return (PostgresException)ctor.Invoke(new object[] { "PG error", "ERROR", "ERROR", sqlState });
        }

        var ex = (PostgresException)RuntimeHelpers.GetUninitializedObject(typeof(PostgresException));
        typeof(PostgresException)
            .GetField("<SqlState>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.SetValue(ex, sqlState);
        return ex;
    }

    [Fact]
    public void IsTransient_WhenAmbiguousCommitOrPostCommit_ShouldAlwaysReturnFalseEvenWhenInnerIsTransient()
    {
        PostgresException transientInner = CreatePostgresException("40001");

        var ambiguous = new TransactionCommitException("Network lost after COMMIT", transientInner, isAmbiguous: true);
        PostgreSqlErrorClassifier.IsTransient(ambiguous).Should().BeFalse();
        PostgreSqlErrorClassifier.IsTransient(new InvalidOperationException("outer", ambiguous)).Should().BeFalse();

        var nonAmbiguous = new TransactionCommitException("Pre-commit failure", transientInner, isAmbiguous: false);
        PostgreSqlErrorClassifier.IsTransient(nonAmbiguous).Should().BeTrue();

        var postCommit = new TransactionPostCommitException("Hook failed", new TimeoutException());
        PostgreSqlErrorClassifier.IsTransient(postCommit).Should().BeFalse();

        var aggregateWithAmbiguous = new AggregateException(new TimeoutException(), ambiguous);
        PostgreSqlErrorClassifier.IsTransient(aggregateWithAmbiguous).Should().BeFalse();

        var benignAggregate = new AggregateException(new InvalidOperationException("a"), new ArgumentException("b"));
        PostgreSqlErrorClassifier.IsTransient(benignAggregate).Should().BeFalse();

        var transientAggregate = new AggregateException(new TimeoutException("socket timeout"));
        PostgreSqlErrorClassifier.IsTransient(transientAggregate).Should().BeTrue();
    }

    [Theory]
    [InlineData("55P03", true)]
    [InlineData("53300", true)]
    [InlineData("08001", true)]
    [InlineData("08003", true)]
    [InlineData("23505", false)]
    [InlineData("42P01", false)]
    public void IsTransient_LockNotAvailableTooManyConnectionsClass08AndPermanentSqlStates_ShouldClassifyAccurately(
        string sqlState,
        bool expectedTransient)
    {
        PostgreSqlErrorClassifier.LockNotAvailableSqlState.Should().Be("55P03");
        PostgreSqlErrorClassifier.TooManyConnectionsSqlState.Should().Be("53300");

        PostgresException pgEx = CreatePostgresException(sqlState);
        PostgreSqlErrorClassifier.IsTransient(pgEx).Should().Be(expectedTransient);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddPostgreSqlTransaction_WhenStringServiceExistsInContainer_ShouldResolveNpgsqlDataSourceConstructorCleanlyAndRegisterAllServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton("unrelated-registered-string");
        services.AddPostgreSqlTransaction("Host=localhost;Port=5432;Database=test;Username=postgres;Password=postgres;Pooling=false");

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Should().BeOfType<PostgreSqlConnectionFactory>();
        scope.ServiceProvider.GetRequiredService<ITransactionManager>().Should().BeOfType<PostgreSqlTransactionManager>();
        scope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();

        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=5432;Database=test;Username=postgres;Password=postgres;Pooling=false");
        var dsServices = new ServiceCollection();
        dsServices.AddPostgreSqlTransaction(dataSource, opts =>
        {
            opts.DeferAcquisitionByDefault = true;
            opts.DefaultIsolationLevel = TransactionIsolationLevel.Serializable;
            opts.DefaultTimeout = TimeSpan.FromSeconds(12);
        });

        await using ServiceProvider dsProvider = dsServices.BuildServiceProvider();
        await using AsyncServiceScope dsScope = dsProvider.CreateAsyncScope();
        PostgreSqlTransactionOptions resolvedOpts = dsScope.ServiceProvider.GetRequiredService<PostgreSqlTransactionOptions>();
        resolvedOpts.DeferAcquisitionByDefault.Should().BeTrue();
        resolvedOpts.DefaultIsolationLevel.Should().Be(TransactionIsolationLevel.Serializable);
        resolvedOpts.DefaultTimeout.Should().Be(TimeSpan.FromSeconds(12));
        dsScope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
        dsScope.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();

        Assert.Throws<ArgumentNullException>(() => new PostgreSqlTransactionManager(null!));

        var isoMgr = new PostgreSqlTransactionManager(
            new PostgreSqlConnectionFactory(dataSource),
            new PostgreSqlTransactionOptions { DefaultIsolationLevel = TransactionIsolationLevel.RepeatableRead, DeferAcquisitionByDefault = true });
        await using (ITransaction isoTx = await isoMgr.BeginAsync())
        {
            isoTx.Context.IsolationLevel.Should().Be(TransactionIsolationLevel.RepeatableRead);
        }

        await using (ITransaction explicitOverrideTx = await isoMgr.BeginAsync(new TransactionOptions
        {
            IsolationLevel = TransactionIsolationLevel.Serializable,
            DeferAcquisition = true
        }))
        {
            explicitOverrideTx.Context.IsolationLevel.Should().Be(TransactionIsolationLevel.Serializable);
        }

        var timeoutOnlyMgr = new PostgreSqlTransactionManager(
            new PostgreSqlConnectionFactory(dataSource),
            new PostgreSqlTransactionOptions { DefaultTimeout = TimeSpan.FromSeconds(5), DeferAcquisitionByDefault = true });
        await using (ITransaction toTx = await timeoutOnlyMgr.BeginAsync())
        {
            toTx.Context.CancellationToken.CanBeCanceled.Should().BeTrue();
        }

        var isoOnlyEagerMgr = new PostgreSqlTransactionManager(
            new DelegateDbConnectionFactory(_ => System.Threading.Tasks.ValueTask.FromException<System.Data.Common.DbConnection>(new InvalidOperationException("stop"))),
            new PostgreSqlTransactionOptions { DefaultIsolationLevel = TransactionIsolationLevel.Serializable });
        await Assert.ThrowsAsync<InvalidOperationException>(() => isoOnlyEagerMgr.BeginAsync());

        var timeoutOnlyEagerMgr = new PostgreSqlTransactionManager(
            new DelegateDbConnectionFactory(_ => System.Threading.Tasks.ValueTask.FromException<System.Data.Common.DbConnection>(new InvalidOperationException("stop"))),
            new PostgreSqlTransactionOptions { DefaultTimeout = TimeSpan.FromMilliseconds(20) });
        await Assert.ThrowsAsync<InvalidOperationException>(() => timeoutOnlyEagerMgr.BeginAsync());
    }
}
