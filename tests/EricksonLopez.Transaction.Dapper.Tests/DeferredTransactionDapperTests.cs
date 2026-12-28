// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EricksonLopez.Transaction.Dapper.Tests;

public sealed class DeferredTransactionDapperTests
{
    [Fact]
    public async Task ExecuteAsyncAndQuerySingleAsync_OnDeferredContext_MaterializesLazilyOnFirstDapperCall()
    {
        string connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();

        await using (var createCmd = keepAlive.CreateCommand())
        {
            createCmd.CommandText = "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);";
            await createCmd.ExecuteNonQueryAsync();
        }

        int openedConnections = 0;
        var factory = new DelegateDbConnectionFactory(async ct =>
        {
            Interlocked.Increment(ref openedConnections);
            var conn = new SqliteConnection(connectionString);
            await conn.OpenAsync(ct);
            return conn;
        });

        var manager = new TransactionManager(factory);

        await using (ITransaction tx = await manager.BeginAsync(TransactionOptions.Deferred))
        {
            var deferred = (IDeferredTransactionContext)tx.Context;
            deferred.IsMaterialized.Should().BeFalse();
            openedConnections.Should().Be(0);

            int rows = await tx.Context.ExecuteAsync(
                "INSERT INTO items (id, name) VALUES (@Id, @Name);",
                new { Id = 7, Name = "LazyDapper" });

            rows.Should().Be(1);
            deferred.IsMaterialized.Should().BeTrue();
            openedConnections.Should().Be(1);

            int count = await tx.Context.QuerySingleAsync<int>("SELECT COUNT(*) FROM items WHERE id = 7;");
            count.Should().Be(1);
            openedConnections.Should().Be(1);

            await tx.CommitAsync();
        }
    }
}
