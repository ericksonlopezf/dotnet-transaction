// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Transaction;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.MsSql;
using Xunit;

namespace EricksonLopez.Transaction.SqlServer.Tests;

[Trait("Category", "Integration")]
public class SqlServerErrorClassifierIntegrationTests : IAsyncLifetime
{
    private readonly MsSqlContainer _msSqlContainer = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
        .Build();

    public async Task InitializeAsync()
    {
        await _msSqlContainer.StartAsync();

        await using var conn = new SqlConnection(_msSqlContainer.GetConnectionString());
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
                CREATE TABLE deadlock_test (id INT PRIMARY KEY, value INT);
                INSERT INTO deadlock_test (id, value) VALUES (1, 100), (2, 200);
                CREATE TABLE sql_tx_audit (id INT PRIMARY KEY, note NVARCHAR(100));
            ";
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        await _msSqlContainer.DisposeAsync();
    }

    [Fact]
    public async Task Classifier_ShouldIdentifyDeadlock_WhenRealDeadlockOccurs()
    {
        // Arrange
        var connectionString = _msSqlContainer.GetConnectionString();

        var task1 = Task.Run(async () =>
        {
            await using var conn1 = new SqlConnection(connectionString);
            await conn1.OpenAsync();
            await using var tx1 = conn1.BeginTransaction();

            await using var cmd1 = conn1.CreateCommand();
            cmd1.Transaction = tx1;
            cmd1.CommandText = "UPDATE deadlock_test SET value = 101 WHERE id = 1";
            await cmd1.ExecuteNonQueryAsync();

            await Task.Delay(500); // Wait for tx2 to lock id 2

            cmd1.CommandText = "UPDATE deadlock_test SET value = 201 WHERE id = 2";
            await cmd1.ExecuteNonQueryAsync();
            tx1.Commit();
        });

        var task2 = Task.Run(async () =>
        {
            await using var conn2 = new SqlConnection(connectionString);
            await conn2.OpenAsync();
            await using var tx2 = conn2.BeginTransaction();

            await using var cmd2 = conn2.CreateCommand();
            cmd2.Transaction = tx2;
            cmd2.CommandText = "UPDATE deadlock_test SET value = 202 WHERE id = 2";
            await cmd2.ExecuteNonQueryAsync();

            await Task.Delay(500); // Wait for tx1 to lock id 1

            cmd2.CommandText = "UPDATE deadlock_test SET value = 102 WHERE id = 1";
            await cmd2.ExecuteNonQueryAsync();
            tx2.Commit();
        });

        // Act
        var exception = await Assert.ThrowsAnyAsync<SqlException>(() => Task.WhenAll(task1, task2));

        // Assert
        var isDeadlock = SqlServerErrorClassifier.IsDeadlock(exception);
        isDeadlock.Should().BeTrue();
    }

    [Fact]
    public async Task TransactionManager_OnRealSqlServer_ShouldSupportCommitRollbackAndSavepoints()
    {
        var services = new ServiceCollection();
        services.AddSqlServerTransaction(_msSqlContainer.GetConnectionString());
        await using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<ITransactionManager>();

        await manager.ExecuteAsync(async outerCtx =>
        {
            await using (var cmd = outerCtx.Connection.CreateCommand())
            {
                cmd.Transaction = outerCtx.Transaction;
                cmd.CommandText = "INSERT INTO sql_tx_audit (id, note) VALUES (1, N'outer_kept');";
                await cmd.ExecuteNonQueryAsync();
            }

            Func<Task> innerAct = () => manager.ExecuteAsync(async innerCtx =>
            {
                await using var cmd = innerCtx.Connection.CreateCommand();
                cmd.Transaction = innerCtx.Transaction;
                cmd.CommandText = "INSERT INTO sql_tx_audit (id, note) VALUES (2, N'inner_rolled_back');";
                await cmd.ExecuteNonQueryAsync();
                throw new InvalidOperationException("Abort savepoint");
            }, new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint });

            await innerAct.Should().ThrowAsync<InvalidOperationException>();

            await using (var cmd2 = outerCtx.Connection.CreateCommand())
            {
                cmd2.Transaction = outerCtx.Transaction;
                cmd2.CommandText = "INSERT INTO sql_tx_audit (id, note) VALUES (3, N'outer_after_savepoint');";
                await cmd2.ExecuteNonQueryAsync();
            }
        });

        Func<Task> rollbackAct = () => manager.ExecuteAsync(async ctx =>
        {
            await using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = "INSERT INTO sql_tx_audit (id, note) VALUES (4, N'rolled_back_tx');";
            await cmd.ExecuteNonQueryAsync();
            throw new InvalidOperationException("Abort full tx");
        });
        await rollbackAct.Should().ThrowAsync<InvalidOperationException>();

        int count = await manager.ExecuteAsync(async ctx =>
        {
            await using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = "SELECT COUNT(*) FROM sql_tx_audit;";
            return (int)(await cmd.ExecuteScalarAsync())!;
        });

        count.Should().Be(2);
    }

    [Fact]
    public async Task BeginAsync_AmbientContext_And_SavepointRollback_WorkAgainstRealSqlServer()
    {
        var services = new ServiceCollection();
        services.AddSqlServerTransaction(_msSqlContainer.GetConnectionString());
        await using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<ITransactionManager>();

        await using (ITransaction outerTx = await manager.BeginAsync())
        {
            manager.CurrentContext.Should().BeSameAs(outerTx.Context);

            await using (var cmd = outerTx.Context.Connection.CreateCommand())
            {
                cmd.Transaction = outerTx.Context.Transaction;
                cmd.CommandText = "INSERT INTO sql_tx_audit (id, note) VALUES (10, N'begin_outer');";
                await cmd.ExecuteNonQueryAsync();
            }

            await using (ITransaction innerTx = await manager.BeginAsync(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint }))
            {
                manager.CurrentContext.Should().BeSameAs(outerTx.Context);
                await using var cmd = innerTx.Context.Connection.CreateCommand();
                cmd.Transaction = innerTx.Context.Transaction;
                cmd.CommandText = "INSERT INTO sql_tx_audit (id, note) VALUES (11, N'begin_inner_rollback');";
                await cmd.ExecuteNonQueryAsync();
                await innerTx.RollbackAsync();
            }

            manager.CurrentContext.Should().BeSameAs(outerTx.Context);
            await outerTx.CommitAsync();
        }

        manager.CurrentContext.Should().BeNull();

        int count = await manager.ExecuteAsync(async ctx =>
        {
            await using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = "SELECT COUNT(*) FROM sql_tx_audit WHERE id IN (10, 11);";
            return (int)(await cmd.ExecuteScalarAsync())!;
        });

        count.Should().Be(1);
    }
}

