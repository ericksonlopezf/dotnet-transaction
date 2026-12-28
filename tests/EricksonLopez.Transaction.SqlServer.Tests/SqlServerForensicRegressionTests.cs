// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using EricksonLopez.Transaction.Exceptions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.Transaction.SqlServer.Tests;

public sealed class SqlServerForensicRegressionTests
{
    private static SqlException CreateSqlException(int errorNumber)
    {
        var ex = (SqlException)RuntimeHelpers.GetUninitializedObject(typeof(SqlException));
        var errorCollection = (SqlErrorCollection)RuntimeHelpers.GetUninitializedObject(typeof(SqlErrorCollection));
        var error = (SqlError)RuntimeHelpers.GetUninitializedObject(typeof(SqlError));

        typeof(SqlError).GetField("_number", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(error, errorNumber);
        typeof(SqlError).GetField("number", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(error, errorNumber);

        FieldInfo? listField = typeof(SqlErrorCollection).GetField("_errors", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? typeof(SqlErrorCollection).GetField("errors", BindingFlags.NonPublic | BindingFlags.Instance);

        if (listField is not null)
        {
            var list = (IList)Activator.CreateInstance(listField.FieldType)!;
            list.Add(error);
            listField.SetValue(errorCollection, list);
        }

        FieldInfo? errorsField = typeof(SqlException).GetField("_errors", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? typeof(SqlException).GetField("errors", BindingFlags.NonPublic | BindingFlags.Instance);
        errorsField?.SetValue(ex, errorCollection);

        FieldInfo? numberField = typeof(SqlException).GetField("_number", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? typeof(SqlException).GetField("number", BindingFlags.NonPublic | BindingFlags.Instance);
        numberField?.SetValue(ex, errorNumber);

        return ex;
    }

    [Fact]
    public void IsTransient_WhenAmbiguousCommitOrPostCommit_ShouldReturnFalse_AndLockRequestTimeout1222ShouldReturnTrue()
    {
        SqlException lockTimeout = CreateSqlException(1222);
        SqlServerErrorClassifier.IsTransient(lockTimeout).Should().BeTrue();

        var ambiguous = new TransactionCommitException("Ambiguous SQL Server commit", lockTimeout, isAmbiguous: true);
        SqlServerErrorClassifier.IsTransient(ambiguous).Should().BeFalse();
        SqlServerErrorClassifier.IsTransient(new InvalidOperationException("wrapped", ambiguous)).Should().BeFalse();

        var nonAmbiguous = new TransactionCommitException("Pre-dispatch failure", lockTimeout, isAmbiguous: false);
        SqlServerErrorClassifier.IsTransient(nonAmbiguous).Should().BeTrue();

        var postCommit = new TransactionPostCommitException("Post-commit hook failed", new TimeoutException());
        SqlServerErrorClassifier.IsTransient(postCommit).Should().BeFalse();

        var aggregateAmbiguous = new AggregateException(new TimeoutException(), ambiguous);
        SqlServerErrorClassifier.IsTransient(aggregateAmbiguous).Should().BeFalse();

        var aggregateNonTransient = new AggregateException(new InvalidOperationException("a"), new ArgumentException("b"));
        SqlServerErrorClassifier.IsTransient(aggregateNonTransient).Should().BeFalse();
    }

    [Fact]
    public async System.Threading.Tasks.Task AddSqlServerTransaction_ShouldRegisterAutonomousRunnerAndDeferredUnitOfWork()
    {
        var services = new ServiceCollection();
        services.AddSqlServerTransaction("Server=localhost;Database=TestDb;Trusted_Connection=True;TrustServerCertificate=True;");

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Should().BeOfType<SqlServerConnectionFactory>();
        scope.ServiceProvider.GetRequiredService<ITransactionManager>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
    }
}
