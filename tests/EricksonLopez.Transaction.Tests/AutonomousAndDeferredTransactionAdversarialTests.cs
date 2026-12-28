// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EricksonLopez.Transaction.Tests;

public sealed class AutonomousAndDeferredTransactionAdversarialTests
{
    [Fact]
    public async Task AutonomousTransactionRunner_ConcurrentMvccWrites_SurvivesOuterRollbackAndRestoresAmbientContext()
    {
        var committedLedger = new ConcurrentQueue<string>();
        int openedConnections = 0;

        var factory = new DelegateDbConnectionFactory(_ =>
        {
            Interlocked.Increment(ref openedConnections);
            DbConnection conn = new MvccSimulatedConnection(committedLedger);
            return ValueTask.FromResult(conn);
        });

        var manager = new TransactionManager(factory);
        var autonomousRunner = new AutonomousTransactionRunner(manager);

        await using (ITransaction outerTx = await manager.BeginAsync())
        {
            Guid outerTxId = outerTx.TransactionId;
            manager.CurrentContext.Should().BeSameAs(outerTx.Context);

            // 1. Stage uncommitted write in outer transaction (which will roll back on functional failure)
            await using (DbCommand outerCmd = outerTx.Context.Connection.CreateCommand())
            {
                outerCmd.Transaction = outerTx.Context.Transaction;
                outerCmd.CommandText = "UPDATE sessions SET last_rotated_at = NOW() WHERE id = 'outer-rolled-back';";
                await outerCmd.ExecuteNonQueryAsync();
            }

            // 2. Durably commit security revocations + audit log on an independent autonomous connection/tx (FND-001)
            await autonomousRunner.ExecuteAsync(async (autonomousCtx, ct) =>
            {
                autonomousCtx.TransactionId.Should().NotBe(outerTxId);
                manager.CurrentContext.Should().BeSameAs(autonomousCtx);
                autonomousCtx.Connection.Should().NotBeSameAs(outerTx.Context.Connection);

                await using DbCommand revokeCmd = autonomousCtx.Connection.CreateCommand();
                revokeCmd.Transaction = autonomousCtx.Transaction;
                revokeCmd.CommandText = "UPDATE sessions SET is_revoked = TRUE WHERE token_family = 'compromised-family';";
                await revokeCmd.ExecuteNonQueryAsync(ct);

                await using DbCommand auditCmd = autonomousCtx.Connection.CreateCommand();
                auditCmd.Transaction = autonomousCtx.Transaction;
                auditCmd.CommandText = "INSERT INTO security_events (code) VALUES ('TOKEN_THEFT_DETECTED');";
                await auditCmd.ExecuteNonQueryAsync(ct);
            });

            // 3. Outer ambient context is strictly restored after autonomous scope exits
            manager.CurrentContext.Should().BeSameAs(outerTx.Context);

            // 4. Outer transaction rolls back!
            await outerTx.RollbackAsync();
        }

        openedConnections.Should().Be(2);
        committedLedger.Should().Equal(
            "UPDATE sessions SET is_revoked = TRUE WHERE token_family = 'compromised-family';",
            "INSERT INTO security_events (code) VALUES ('TOKEN_THEFT_DETECTED');");
    }

    [Fact]
    public async Task AutonomousTransactionRunner_WhenOuterExecuteAsyncThrowsUnhandledException_SurvivesAutoRollback()
    {
        var committedLedger = new ConcurrentQueue<string>();
        var factory = new DelegateDbConnectionFactory(_ =>
        {
            DbConnection conn = new MvccSimulatedConnection(committedLedger);
            return ValueTask.FromResult(conn);
        });

        var manager = new TransactionManager(factory);
        var autonomousRunner = new AutonomousTransactionRunner(manager);

        Func<Task> act = () => manager.ExecuteAsync(async outerCtx =>
        {
            await using (DbCommand outerCmd = outerCtx.Connection.CreateCommand())
            {
                outerCmd.Transaction = outerCtx.Transaction;
                outerCmd.CommandText = "INSERT INTO orders (id) VALUES ('discarded-on-exception');";
                await outerCmd.ExecuteNonQueryAsync();
            }

            int attempts = await autonomousRunner.ExecuteAsync(async ct =>
            {
                ITransactionContext autonomousAmbient = manager.CurrentContext!;
                autonomousAmbient.Should().NotBeSameAs(outerCtx);

                await using DbCommand lockoutCmd = autonomousAmbient.Connection.CreateCommand();
                lockoutCmd.Transaction = autonomousAmbient.Transaction;
                lockoutCmd.CommandText = "INSERT INTO login_attempts (email, outcome) VALUES ('attacker@example.com', 'LOCKED_OUT');";
                await lockoutCmd.ExecuteNonQueryAsync(ct);
                return 5;
            });

            attempts.Should().Be(5);
            manager.CurrentContext.Should().BeSameAs(outerCtx);

            throw new InvalidOperationException("Unhandled outer failure after autonomous security commit.");
        });

        await act.Should().ThrowAsync<InvalidOperationException>();
        manager.CurrentContext.Should().BeNull();
        committedLedger.Should().ContainSingle()
            .Which.Should().Be("INSERT INTO login_attempts (email, outcome) VALUES ('attacker@example.com', 'LOCKED_OUT');");
    }

    [Fact]
    public async Task DeferredTransaction_DuringPreFlightHttpAndKdfFailure_OpensZeroConnections()
    {
        int connectionCreatedCount = 0;
        var interceptor = new ReentrantLifecycleInterceptor();
        var factory = new DelegateDbConnectionFactory(_ =>
        {
            Interlocked.Increment(ref connectionCreatedCount);
            var conn = new SqliteConnection("Data Source=:memory:");
            return new ValueTask<DbConnection>(conn);
        });

        var manager = new TransactionManager(factory, lifecycleInterceptors: [interceptor]);

        await using (ITransaction tx = await manager.BeginAsync(TransactionOptions.Deferred))
        {
            var deferredCtx = tx.Context.Should().BeAssignableTo<IDeferredTransactionContext>().Subject;
            deferredCtx.IsMaterialized.Should().BeFalse();
            deferredCtx.ActiveConnection.Should().BeNull();
            deferredCtx.ActiveTransaction.Should().BeNull();

            // Simulate slow external HIBP check + Argon2id KDF that rejects breached password before touching DB (FND-040)
            await Task.Yield();

            connectionCreatedCount.Should().Be(0);
            interceptor.OpenedCount.Should().Be(0);

            await tx.RollbackAsync();
            tx.State.Should().Be(TransactionState.RolledBack);
        }

        connectionCreatedCount.Should().Be(0);
        interceptor.OpenedCount.Should().Be(0);
    }

    [Fact]
    public async Task DeferredTransaction_MaterializesExactlyOnceOnFirstSqlAndRunsReentrantLifecycleInterceptor()
    {
        string connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();

        await using (DbCommand schemaCmd = keepAlive.CreateCommand())
        {
            schemaCmd.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, password_hash TEXT NOT NULL);";
            await schemaCmd.ExecuteNonQueryAsync();
        }

        int connectionCreatedCount = 0;
        var interceptor = new ReentrantLifecycleInterceptor();
        var factory = new DelegateDbConnectionFactory(async ct =>
        {
            Interlocked.Increment(ref connectionCreatedCount);
            var conn = new SqliteConnection(connectionString);
            await conn.OpenAsync(ct);
            return conn;
        });

        var services = new ServiceCollection();
        services.AddSingleton<ITransactionLifecycleInterceptor>(interceptor);
        services.AddTransaction(_ => factory);

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        var manager = scope.ServiceProvider.GetRequiredService<ITransactionManager>();
        var deferredUow = scope.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>();
        var autonomous = scope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>();
        autonomous.Should().NotBeNull();

        await using (ITransaction tx = await manager.BeginAsync(TransactionOptions.Deferred))
        {
            // Phase 1: Pre-DB Argon2id KDF computation — zero pooled DB connections held!
            deferredUow.HasMaterializedTransaction.Should().BeFalse();
            connectionCreatedCount.Should().Be(0);
            interceptor.OpenedCount.Should().Be(0);

            // Phase 2: Explicit materialization when entering persistence phase
            ITransactionContext materialized = await deferredUow.EnsureTransactionAsync();
            deferredUow.HasMaterializedTransaction.Should().BeTrue();
            connectionCreatedCount.Should().Be(1);
            interceptor.OpenedCount.Should().Be(1);
            interceptor.LastObservedConnectionState.Should().Be(System.Data.ConnectionState.Open);
            interceptor.HadNonNullTransaction.Should().BeTrue();

            await using (DbCommand insertCmd = materialized.Connection.CreateCommand())
            {
                insertCmd.Transaction = materialized.Transaction;
                insertCmd.CommandText = "INSERT INTO users (id, password_hash) VALUES (42, '$argon2id$v=19$m=65536');";
                await insertCmd.ExecuteNonQueryAsync();
            }

            // Subsequent EnsureMaterializedAsync calls are idempotent no-ops
            await ((IDeferredTransactionContext)tx.Context).EnsureMaterializedAsync();
            connectionCreatedCount.Should().Be(1);
            interceptor.OpenedCount.Should().Be(1);

            await tx.CommitAsync();
        }

        await using var verifyConn = new SqliteConnection(connectionString);
        await verifyConn.OpenAsync();
        await using DbCommand countCmd = verifyConn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM users WHERE id = 42;";
        long count = (long)(await countCmd.ExecuteScalarAsync())!;
        count.Should().Be(1);
    }
}
