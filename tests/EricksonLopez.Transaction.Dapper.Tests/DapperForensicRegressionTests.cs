// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EricksonLopez.Transaction.Dapper.Tests;

public sealed class DapperForensicRegressionTests
{
    private sealed class DapperSessionConfigInterceptor : ITransactionLifecycleInterceptor
    {
        public int ExecutionCount;

        public async Task OnTransactionOpenedAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref ExecutionCount);
            await context.ExecuteAsync(
                "INSERT INTO session_audit (event_name) VALUES (@EventName);",
                new { EventName = "RLS_CONFIGURED" },
                cancellationToken: cancellationToken);
        }
    }

    [Fact]
    public async Task DeferredAcquisition_WithLifecycleInterceptorExecutingDapperSql_ShouldNotDeadlock()
    {
        string connectionString = $"Data Source=dapper_reentrant_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();
        await using (SqliteCommand setup = keepAlive.CreateCommand())
        {
            setup.CommandText = @"
                CREATE TABLE session_audit (id INTEGER PRIMARY KEY AUTOINCREMENT, event_name TEXT NOT NULL);
                CREATE TABLE orders (id INTEGER PRIMARY KEY, code TEXT NOT NULL);";
            await setup.ExecuteNonQueryAsync();
        }

        var interceptor = new DapperSessionConfigInterceptor();
        var factory = new DelegateDbConnectionFactory(async ct =>
        {
            var conn = new SqliteConnection(connectionString);
            await conn.OpenAsync(ct);
            return conn;
        });

        var manager = new TransactionManager(factory, logger: null, dialects: null, lifecycleInterceptors: new[] { interceptor });

        using var watchdogCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await manager.ExecuteAsync(async ctx =>
        {
            var deferred = (IDeferredTransactionContext)ctx;
            deferred.IsMaterialized.Should().BeFalse();

            await ctx.ExecuteAsync(
                "INSERT INTO orders (id, code) VALUES (1, 'ORD-001');",
                cancellationToken: ctx.CancellationToken);

            deferred.IsMaterialized.Should().BeTrue();
            interceptor.ExecutionCount.Should().Be(1);
        }, TransactionOptions.Deferred, watchdogCts.Token);

        await using SqliteCommand check = keepAlive.CreateCommand();
        check.CommandText = "SELECT (SELECT COUNT(*) FROM session_audit) + (SELECT COUNT(*) FROM orders);";
        long total = (long)(await check.ExecuteScalarAsync())!;
        total.Should().Be(2L);
    }

    [Fact]
    public async Task AllDapperExtensions_WhenSqlNullOrWhitespace_ShouldFailBeforeMaterializingDeferredConnection()
    {
        int connectionOpens = 0;
        var manager = new TransactionManager(new DelegateDbConnectionFactory(_ =>
        {
            Interlocked.Increment(ref connectionOpens);
            throw new InvalidOperationException("Should not open connection on invalid SQL.");
        }));

        await using ITransaction tx = await manager.BeginAsync(TransactionOptions.Deferred);
        ITransactionContext ctx = tx.Context;

        Assert.Throws<ArgumentNullException>(() => ctx.AsCommand(null!));
        Assert.Throws<ArgumentException>(() => ctx.AsCommand("   "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.ExecuteAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.QueryAsync<int>(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.QueryFirstOrDefaultAsync<int>(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.QueryFirstAsync<int>(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.QuerySingleOrDefaultAsync<int>(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.QuerySingleAsync<int>(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.ExecuteScalarAsync<int>(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.QueryMultipleAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.ExecuteReaderAsync(" "));

        connectionOpens.Should().Be(0);
    }

    [Fact]
    public async Task AsCommand_WithDualCancelableTokens_ShouldEnlistCleanupAndDisposeOnCommitRollbackAndException()
    {
        string connectionString = $"Data Source=dapper_cmd_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();
        await using (SqliteCommand setup = keepAlive.CreateCommand())
        {
            setup.CommandText = "CREATE TABLE kv (k TEXT PRIMARY KEY, v INT NOT NULL); INSERT INTO kv VALUES ('a', 10);";
            await setup.ExecuteNonQueryAsync();
        }

        var manager = new TransactionManager(new DelegateDbConnectionFactory(async ct =>
        {
            var conn = new SqliteConnection(connectionString);
            await conn.OpenAsync(ct);
            return conn;
        }));

        using var callerCts = new CancellationTokenSource();
        var timedOpts = TransactionOptions.WithTimeout(TimeSpan.FromSeconds(10));

        CommandDefinition capturedCommitCmd = default;
        await manager.ExecuteAsync(async ctx =>
        {
            capturedCommitCmd = ctx.AsCommand("SELECT v FROM kv WHERE k = @K;", new { K = "a" }, cancellationToken: callerCts.Token);
            int val = await ctx.Connection.QuerySingleAsync<int>(capturedCommitCmd);
            val.Should().Be(10);
            ctx.Enlistments.Should().HaveCount(1);
            _ = capturedCommitCmd.CancellationToken.WaitHandle;
        }, timedOpts, callerCts.Token);
        Assert.Throws<ObjectDisposedException>(() => _ = capturedCommitCmd.CancellationToken.WaitHandle);

        CommandDefinition rbCmd;
        await using (ITransaction rbTx = await manager.BeginAsync(timedOpts, callerCts.Token))
        {
            rbCmd = rbTx.Context.AsCommand("SELECT 1;", cancellationToken: callerCts.Token);
            rbCmd.CancellationToken.CanBeCanceled.Should().BeTrue();
            await rbTx.RollbackAsync();
        }
        Assert.Throws<ObjectDisposedException>(() => _ = rbCmd.CancellationToken.WaitHandle);

        CommandDefinition exCmd = default;
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ExecuteAsync(ctx =>
        {
            exCmd = ctx.AsCommand("SELECT 1;", cancellationToken: callerCts.Token);
            throw new InvalidOperationException("boom");
        }, timedOpts, callerCts.Token));
        Assert.Throws<ObjectDisposedException>(() => _ = exCmd.CancellationToken.WaitHandle);

        ITransaction disposedTx = await manager.BeginAsync(timedOpts, callerCts.Token);
        ITransactionContext disposedCtx = disposedTx.Context;
        await disposedTx.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => disposedCtx.AsCommand("SELECT 1;", cancellationToken: callerCts.Token));
    }

    [Fact]
    public async Task ExecuteReaderAsync_And_QueryMultipleAsync_WithDualCancelableTokens_ShouldProxyAllReaderMembersAndDisposeCleanly()
    {
        string connectionString = $"Data Source=dapper_reader_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();
        await using (SqliteCommand setup = keepAlive.CreateCommand())
        {
            setup.CommandText = @"
                CREATE TABLE metrics (
                    id INTEGER PRIMARY KEY,
                    flag INTEGER NOT NULL,
                    code TEXT NOT NULL,
                    ratio REAL NOT NULL,
                    amount NUMERIC NOT NULL,
                    payload BLOB NOT NULL,
                    note TEXT NULL
                );
                INSERT INTO metrics VALUES (1, 1, 'A', 1.5, 99.95, X'010203', NULL);";
            await setup.ExecuteNonQueryAsync();
        }

        var manager = new TransactionManager(new DelegateDbConnectionFactory(async ct =>
        {
            var conn = new SqliteConnection(connectionString);
            await conn.OpenAsync(ct);
            return conn;
        }));

        using var callerCts = new CancellationTokenSource();
        var timedOpts = TransactionOptions.WithTimeout(TimeSpan.FromSeconds(15));

        await manager.ExecuteAsync(async ctx =>
        {
            using (SqlMapper.GridReader grid = await ctx.QueryMultipleAsync(
                "SELECT id FROM metrics; SELECT code FROM metrics;",
                cancellationToken: callerCts.Token))
            {
                int id = await grid.ReadSingleAsync<int>();
                string code = await grid.ReadSingleAsync<string>();
                id.Should().Be(1);
                code.Should().Be("A");
            }

            using IDataReader reader = await ctx.ExecuteReaderAsync(
                "SELECT id, flag, code, ratio, amount, payload, note FROM metrics;",
                cancellationToken: callerCts.Token);

            reader.IsClosed.Should().BeFalse();
            reader.FieldCount.Should().Be(7);
            reader.Depth.Should().Be(0);
            _ = reader.RecordsAffected;
            _ = reader.GetSchemaTable();

            reader.Read().Should().BeTrue();
            reader[0].Should().NotBeNull();
            reader["code"].Should().Be("A");
            reader.GetName(2).Should().Be("code");
            reader.GetOrdinal("code").Should().Be(2);
            reader.GetDataTypeName(0).Should().NotBeNull();
            reader.GetFieldType(0).Should().NotBeNull();
            reader.GetInt64(0).Should().Be(1L);
            reader.GetInt32(0).Should().Be(1);
            reader.GetInt16(0).Should().Be(1);
            reader.GetByte(1).Should().Be(1);
            reader.GetBoolean(1).Should().BeTrue();
            reader.GetString(2).Should().Be("A");
            reader.GetChar(2).Should().Be('A');
            reader.GetDouble(3).Should().Be(1.5d);
            reader.GetFloat(3).Should().Be(1.5f);
            reader.GetDecimal(4).Should().Be(99.95m);
            reader.GetValue(2).Should().Be("A");
            reader.IsDBNull(6).Should().BeTrue();

            var values = new object[7];
            reader.GetValues(values).Should().Be(7);

            var byteBuf = new byte[3];
            reader.GetBytes(5, 0, byteBuf, 0, 3).Should().Be(3L);
            byteBuf.Should().Equal(new byte[] { 1, 2, 3 });

            var charBuf = new char[1];
            reader.GetChars(2, 0, charBuf, 0, 1).Should().Be(1L);
            charBuf[0].Should().Be('A');

            _ = reader.NextResult();
            reader.Close();
            reader.IsClosed.Should().BeTrue();
        }, timedOpts, callerCts.Token);

        await manager.ExecuteAsync(async ctx =>
        {
            await ctx.ExecuteAsync("UPDATE metrics SET flag = 1 WHERE id = 1;", cancellationToken: callerCts.Token);
            (await ctx.QueryFirstOrDefaultAsync<int>("SELECT id FROM metrics;", cancellationToken: callerCts.Token)).Should().Be(1);
            (await ctx.QueryFirstAsync<int>("SELECT id FROM metrics;", cancellationToken: callerCts.Token)).Should().Be(1);
            (await ctx.QuerySingleOrDefaultAsync<int>("SELECT id FROM metrics;", cancellationToken: callerCts.Token)).Should().Be(1);
            (await ctx.QuerySingleAsync<int>("SELECT id FROM metrics;", cancellationToken: callerCts.Token)).Should().Be(1);
            (await ctx.ExecuteScalarAsync<int>("SELECT id FROM metrics;", cancellationToken: callerCts.Token)).Should().Be(1);

            await Assert.ThrowsAnyAsync<SqliteException>(() =>
                ctx.QueryMultipleAsync("SELECT * FROM missing_tbl;", cancellationToken: callerCts.Token));
            await Assert.ThrowsAnyAsync<SqliteException>(() =>
                ctx.ExecuteReaderAsync("SELECT * FROM missing_tbl;", cancellationToken: callerCts.Token));
        }, timedOpts, callerCts.Token);

        await manager.ExecuteAsync(async ctx =>
        {
            await Assert.ThrowsAnyAsync<SqliteException>(() => ctx.QueryMultipleAsync("SELECT * FROM missing_tbl;"));
            await Assert.ThrowsAnyAsync<SqliteException>(() => ctx.ExecuteReaderAsync("SELECT * FROM missing_tbl;"));
        });

        using var dummyCts = new CancellationTokenSource();
        Assert.Throws<ArgumentNullException>(() => new EricksonLopez.Transaction.Dapper.Internal.LinkedTokenDataReader(null!, dummyCts));
        using (IDataReader rawReader = keepAlive.ExecuteReader("SELECT 1;"))
        {
            Assert.Throws<ArgumentNullException>(() => new EricksonLopez.Transaction.Dapper.Internal.LinkedTokenDataReader(rawReader, null!));
            var closeCts = new CancellationTokenSource();
            var wrappedClose = new EricksonLopez.Transaction.Dapper.Internal.LinkedTokenDataReader(rawReader, closeCts);
            wrappedClose.Close();
            Assert.Throws<ObjectDisposedException>(() => _ = closeCts.Token.WaitHandle);
            wrappedClose.Close();
        }

        using (IDataReader rawReader2 = keepAlive.ExecuteReader("SELECT 1;"))
        {
            var disposeCts = new CancellationTokenSource();
            var wrappedDispose = new EricksonLopez.Transaction.Dapper.Internal.LinkedTokenDataReader(rawReader2, disposeCts);
            wrappedDispose.Dispose();
            Assert.Throws<ObjectDisposedException>(() => _ = disposeCts.Token.WaitHandle);
        }

        var ctsCommit = new CancellationTokenSource();
        var tokenEnlistment = new EricksonLopez.Transaction.Dapper.Internal.DisposableTokenEnlistment(ctsCommit);
        await tokenEnlistment.AfterCommitAsync(null!);
        Assert.Throws<ObjectDisposedException>(() => _ = ctsCommit.Token.WaitHandle);
        await tokenEnlistment.AfterCommitAsync(null!);

        var ctsRollback = new CancellationTokenSource();
        var rollbackEnlistment = new EricksonLopez.Transaction.Dapper.Internal.DisposableTokenEnlistment(ctsRollback);
        await rollbackEnlistment.AfterRollbackAsync(null!);
        Assert.Throws<ObjectDisposedException>(() => _ = ctsRollback.Token.WaitHandle);

        var ctsException = new CancellationTokenSource();
        var exceptionEnlistment = new EricksonLopez.Transaction.Dapper.Internal.DisposableTokenEnlistment(ctsException);
        await exceptionEnlistment.OnExceptionAsync(null!, new InvalidOperationException("err"));
        Assert.Throws<ObjectDisposedException>(() => _ = ctsException.Token.WaitHandle);

        await manager.ExecuteAsync(async ctx =>
        {
            ctx.Enlistments.Should().BeEmpty();
            using (SqlMapper.GridReader grid2 = await ctx.QueryMultipleAsync("SELECT 1; SELECT 2;", cancellationToken: callerCts.Token))
            {
                (await grid2.ReadSingleAsync<int>()).Should().Be(1);
            }
            ctx.Enlistments.Should().HaveCount(1);

            using (IDataReader readerDual = await ctx.ExecuteReaderAsync("SELECT id FROM metrics;", cancellationToken: callerCts.Token))
            {
                readerDual.GetType().Name.Should().Be("LinkedTokenDataReader");
                readerDual.Read().Should().BeTrue();
            }

            List<string> codes = (await ctx.QueryAsync<string>(
                "SELECT code FROM metrics;",
                cancellationToken: callerCts.Token)).ToList();
            codes.Should().ContainSingle().Which.Should().Be("A");
        }, timedOpts, callerCts.Token);

        await manager.ExecuteAsync(async ctx =>
        {
            using IDataReader readerSingle = await ctx.ExecuteReaderAsync("SELECT id FROM metrics;");
            readerSingle.GetType().Name.Should().NotBe("LinkedTokenDataReader");
            ctx.Enlistments.Should().BeEmpty();
        });
    }
}
