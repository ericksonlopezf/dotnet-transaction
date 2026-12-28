// Copyright © Erickson Lopez. MIT License.
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace EricksonLopez.Transaction.PostgreSql.Tests;

public sealed class PostgreSqlDeferredTransactionManagerTests
{
    [Fact]
    public async Task PostgreSqlTransactionManager_WhenDeferAcquisitionByDefaultTrue_DoesNotOpenConnectionUntilFirstSqlAccess()
    {
        int connectionFactoryCalls = 0;
        var dataSource = NpgsqlDataSource.Create("Host=localhost;Port=5432;Database=nonexistent_test;Username=postgres;Password=postgres");
        var factory = new DelegateDbConnectionFactory(_ =>
        {
            Interlocked.Increment(ref connectionFactoryCalls);
            DbConnection conn = dataSource.CreateConnection();
            return ValueTask.FromResult(conn);
        });

        var options = new PostgreSqlTransactionOptions
        {
            DeferAcquisitionByDefault = true
        };

        var manager = new PostgreSqlTransactionManager(factory, options);

        await using (ITransaction tx = await manager.BeginAsync())
        {
            var deferred = tx.Context.Should().BeAssignableTo<IDeferredTransactionContext>().Subject;
            deferred.IsMaterialized.Should().BeFalse();
            connectionFactoryCalls.Should().Be(0);

            await tx.RollbackAsync();
        }

        connectionFactoryCalls.Should().Be(0);
        await dataSource.DisposeAsync();
    }

    [Fact]
    public void AddPostgreSqlTransaction_WithConfigure_RegistersDeferredAndAutonomousServices()
    {
        var services = new ServiceCollection();
        services.AddPostgreSqlTransaction(
            "Host=localhost;Database=test;Username=postgres;Password=postgres",
            opts => opts.DeferAcquisitionByDefault = true);

        using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();

        scope.ServiceProvider.GetService<ITransactionManager>().Should().BeOfType<PostgreSqlTransactionManager>();
        scope.ServiceProvider.GetService<IAutonomousTransactionRunner>().Should().NotBeNull();
        scope.ServiceProvider.GetService<IDeferredTransactionUnitOfWork>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<PostgreSqlTransactionOptions>().DeferAcquisitionByDefault.Should().BeTrue();
    }
}
