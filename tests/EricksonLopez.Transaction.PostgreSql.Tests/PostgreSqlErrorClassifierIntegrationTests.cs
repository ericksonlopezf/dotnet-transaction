// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Transaction;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace EricksonLopez.Transaction.PostgreSql.Tests;

[Trait("Category", "Integration")]
public class PostgreSqlErrorClassifierIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgreSqlContainer = new PostgreSqlBuilder("postgres:15-alpine")
        .Build();

    public async Task InitializeAsync()
    {
        await _postgreSqlContainer.StartAsync();

        await using var conn = new NpgsqlConnection(_postgreSqlContainer.GetConnectionString());
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
                CREATE TABLE deadlock_test (id INT PRIMARY KEY, value INT);
                INSERT INTO deadlock_test (id, value) VALUES (1, 100), (2, 200);
                CREATE TABLE pg_tx_audit (id INT PRIMARY KEY, note TEXT);
            ";
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        await _postgreSqlContainer.DisposeAsync();
    }

    [Fact]
    public async Task Classifier_ShouldIdentifyDeadlock_WhenRealDeadlockOccurs()
    {
        // Arrange
        var connectionString = _postgreSqlContainer.GetConnectionString();

        var task1 = Task.Run(async () =>
        {
            await using var conn1 = new NpgsqlConnection(connectionString);
            await conn1.OpenAsync();
            await using var tx1 = await conn1.BeginTransactionAsync();

            await using var cmd1 = conn1.CreateCommand();
            cmd1.Transaction = tx1;
            cmd1.CommandText = "UPDATE deadlock_test SET value = 101 WHERE id = 1";
            await cmd1.ExecuteNonQueryAsync();

            await Task.Delay(500); // Wait for tx2 to lock id 2

            cmd1.CommandText = "UPDATE deadlock_test SET value = 201 WHERE id = 2";
            await cmd1.ExecuteNonQueryAsync();
            await tx1.CommitAsync();
        });

        var task2 = Task.Run(async () =>
        {
            await using var conn2 = new NpgsqlConnection(connectionString);
            await conn2.OpenAsync();
            await using var tx2 = await conn2.BeginTransactionAsync();

            await using var cmd2 = conn2.CreateCommand();
            cmd2.Transaction = tx2;
            cmd2.CommandText = "UPDATE deadlock_test SET value = 202 WHERE id = 2";
            await cmd2.ExecuteNonQueryAsync();

            await Task.Delay(500); // Wait for tx1 to lock id 1

            cmd2.CommandText = "UPDATE deadlock_test SET value = 102 WHERE id = 1";
            await cmd2.ExecuteNonQueryAsync();
            await tx2.CommitAsync();
        });

        // Act
        var exception = await Assert.ThrowsAnyAsync<PostgresException>(() => Task.WhenAll(task1, task2));

        // Assert
        var isDeadlock = PostgreSqlErrorClassifier.IsDeadlock(exception);
        isDeadlock.Should().BeTrue();
    }

    [Fact]
    public async Task TransactionManager_OnRealPostgreSql_ShouldSupportCommitRollbackSavepointsReadOnlyAnd25P02PoolRecovery()
    {
        var services = new ServiceCollection();
        services.AddPostgreSqlTransaction(_postgreSqlContainer.GetConnectionString());
        await using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<ITransactionManager>();

        // 1. Commit + nested savepoint partial rollback
        await manager.ExecuteAsync(async outerCtx =>
        {
            await using (var cmd = outerCtx.Connection.CreateCommand())
            {
                cmd.Transaction = outerCtx.Transaction;
                cmd.CommandText = "INSERT INTO pg_tx_audit (id, note) VALUES (1, 'committed_outer');";
                await cmd.ExecuteNonQueryAsync();
            }

            // Trigger SQL error inside savepoint (which causes 25P02 until ROLLBACK TO SAVEPOINT)
            Func<Task> innerAct = () => manager.ExecuteAsync(async innerCtx =>
            {
                await using var cmd = innerCtx.Connection.CreateCommand();
                cmd.Transaction = innerCtx.Transaction;
                cmd.CommandText = "INSERT INTO pg_tx_audit (id, note) VALUES (1, 'duplicate_pk_error');";
                await cmd.ExecuteNonQueryAsync();
            }, new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint });

            await innerAct.Should().ThrowAsync<PostgresException>();

            // Verify outer transaction recovered from 25P02 via ROLLBACK TO SAVEPOINT and can still execute SQL
            await using (var cmdAfterSp = outerCtx.Connection.CreateCommand())
            {
                cmdAfterSp.Transaction = outerCtx.Transaction;
                cmdAfterSp.CommandText = "INSERT INTO pg_tx_audit (id, note) VALUES (2, 'after_savepoint_recovery');";
                await cmdAfterSp.ExecuteNonQueryAsync();
            }
        });

        // 2. Full rollback on unhandled exception + connection pool cleanliness afterwards
        Func<Task> rollbackAct = () => manager.ExecuteAsync(async ctx =>
        {
            await using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = "INSERT INTO pg_tx_audit (id, note) VALUES (3, 'should_be_rolled_back');";
            await cmd.ExecuteNonQueryAsync();
            throw new InvalidOperationException("Simulated failure");
        });
        await rollbackAct.Should().ThrowAsync<InvalidOperationException>();

        // 3. Read-only transaction enforcement on PostgreSQL (SET TRANSACTION READ ONLY)
        long persistedCount = await manager.ExecuteAsync(async ctx =>
        {
            await using var readCmd = ctx.Connection.CreateCommand();
            readCmd.Transaction = ctx.Transaction;
            readCmd.CommandText = "SELECT COUNT(*) FROM pg_tx_audit;";
            long count = (long)(await readCmd.ExecuteScalarAsync())!;

            await using var writeCmd = ctx.Connection.CreateCommand();
            writeCmd.Transaction = ctx.Transaction;
            writeCmd.CommandText = "INSERT INTO pg_tx_audit (id, note) VALUES (99, 'forbidden_in_readonly');";
            Func<Task> writeAct = () => writeCmd.ExecuteNonQueryAsync();
            var pgEx = await writeAct.Should().ThrowAsync<PostgresException>();
            pgEx.Which.SqlState.Should().Be("25006"); // read_only_sql_transaction

            throw new InvalidOperationException("Abort aborted read-only tx");
        }, TransactionOptions.ReadOnlyMode).ContinueWith(_ => 0L);

        // Verify final persisted rows in clean read-only transaction
        persistedCount = await manager.ExecuteAsync(async ctx =>
        {
            await using var readCmd = ctx.Connection.CreateCommand();
            readCmd.Transaction = ctx.Transaction;
            readCmd.CommandText = "SELECT COUNT(*) FROM pg_tx_audit;";
            return (long)(await readCmd.ExecuteScalarAsync())!;
        }, TransactionOptions.ReadOnlyMode);

        persistedCount.Should().Be(2);
    }

    [Fact]
    public async Task ReadOnlyTransaction_WhenExecutingInsertAgainstRealPostgreSql_ShouldThrow25006()
    {
        var services = new ServiceCollection();
        services.AddPostgreSqlTransaction(_postgreSqlContainer.GetConnectionString());
        await using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<ITransactionManager>();

        Func<Task> act = () => manager.ExecuteAsync(async ctx =>
        {
            await using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = "INSERT INTO pg_tx_audit (id, note) VALUES (999, 'readonly_violation');";
            await cmd.ExecuteNonQueryAsync();
        }, TransactionOptions.ReadOnlyMode);

        var ex = await act.Should().ThrowAsync<PostgresException>();
        ex.Which.SqlState.Should().Be("25006");
    }

    [Fact]
    public async Task BeginAsync_AmbientContext_And_SavepointRollback_WorkAgainstRealPostgreSql()
    {
        var services = new ServiceCollection();
        services.AddPostgreSqlTransaction(_postgreSqlContainer.GetConnectionString());
        await using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<ITransactionManager>();

        await using (ITransaction outerTx = await manager.BeginAsync())
        {
            manager.CurrentContext.Should().BeSameAs(outerTx.Context);

            await using (var cmd = outerTx.Context.Connection.CreateCommand())
            {
                cmd.Transaction = outerTx.Context.Transaction;
                cmd.CommandText = "INSERT INTO pg_tx_audit (id, note) VALUES (10, 'begin_outer');";
                await cmd.ExecuteNonQueryAsync();
            }

            await using (ITransaction innerTx = await manager.BeginAsync(new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint }))
            {
                manager.CurrentContext.Should().BeSameAs(outerTx.Context);
                await using var cmd = innerTx.Context.Connection.CreateCommand();
                cmd.Transaction = innerTx.Context.Transaction;
                cmd.CommandText = "INSERT INTO pg_tx_audit (id, note) VALUES (11, 'begin_inner_rollback');";
                await cmd.ExecuteNonQueryAsync();
                await innerTx.RollbackAsync();
            }

            manager.CurrentContext.Should().BeSameAs(outerTx.Context);
            await outerTx.CommitAsync();
        }

        manager.CurrentContext.Should().BeNull();

        long count = await manager.ExecuteAsync(async ctx =>
        {
            await using var cmd = ctx.Connection.CreateCommand();
            cmd.Transaction = ctx.Transaction;
            cmd.CommandText = "SELECT COUNT(*) FROM pg_tx_audit WHERE id IN (10, 11);";
            return (long)(await cmd.ExecuteScalarAsync())!;
        }, TransactionOptions.ReadOnlyMode);

        count.Should().Be(1);
    }
}

