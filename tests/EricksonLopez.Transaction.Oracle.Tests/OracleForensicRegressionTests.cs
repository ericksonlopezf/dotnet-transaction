// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using EricksonLopez.Transaction.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Oracle.ManagedDataAccess.Client;
using Xunit;

namespace EricksonLopez.Transaction.Oracle.Tests;

public sealed class OracleForensicRegressionTests
{
    private static OracleException CreateOracleException(int errorNumber)
    {
        var ex = (OracleException)RuntimeHelpers.GetUninitializedObject(typeof(OracleException));
        var errCol = (OracleErrorCollection)RuntimeHelpers.GetUninitializedObject(typeof(OracleErrorCollection));
        var err = (OracleError)RuntimeHelpers.GetUninitializedObject(typeof(OracleError));

        typeof(OracleError).GetField("m_number", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(err, errorNumber);
        typeof(ArrayList).GetField("_items", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(errCol, new object[] { err });
        typeof(ArrayList).GetField("_size", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(errCol, 1);
        typeof(OracleException).GetField("m_errors", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(ex, errCol);

        return ex;
    }

    [Fact]
    public void IsTransient_WhenOra30006OrAmbiguousCommit_ShouldClassifyAccurately()
    {
        OracleException ora30006 = CreateOracleException(30006);
        OracleErrorClassifier.IsTransient(ora30006).Should().BeTrue();

        var ambiguous = new TransactionCommitException("Ambiguous Oracle commit", ora30006, isAmbiguous: true);
        OracleErrorClassifier.IsTransient(ambiguous).Should().BeFalse();
        OracleErrorClassifier.IsTransient(new InvalidOperationException("wrapped", ambiguous)).Should().BeFalse();

        var nonAmbiguous = new TransactionCommitException("Pre-commit failure", ora30006, isAmbiguous: false);
        OracleErrorClassifier.IsTransient(nonAmbiguous).Should().BeTrue();

        var postCommit = new TransactionPostCommitException("Post-commit failed", new TimeoutException());
        OracleErrorClassifier.IsTransient(postCommit).Should().BeFalse();

        var aggregateAmbiguous = new AggregateException(new TimeoutException(), ambiguous);
        OracleErrorClassifier.IsTransient(aggregateAmbiguous).Should().BeFalse();

        var aggregateBenign = new AggregateException(new InvalidOperationException("a"), new ArgumentException("b"));
        OracleErrorClassifier.IsTransient(aggregateBenign).Should().BeFalse();
    }

    [Fact]
    public async System.Threading.Tasks.Task AddOracleTransaction_ShouldRegisterFullServiceGraph()
    {
        var services = new ServiceCollection();
        services.AddOracleTransaction("Data Source=(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=localhost)(PORT=1521))(CONNECT_DATA=(SERVICE_NAME=FREEPDB1)));User Id=system;Password=secret;");

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Should().BeOfType<OracleConnectionFactory>();
        scope.ServiceProvider.GetRequiredService<ITransactionManager>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
    }
}
