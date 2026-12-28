// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xunit;

namespace EricksonLopez.Transaction.EntityFrameworkCore.Tests;

public sealed class EfCoreDeferredAndBindingRegressionTests
{
    private sealed class LedgerItem
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
    }

    private sealed class LedgerDbContext : DbContext
    {
        public LedgerDbContext(DbContextOptions<LedgerDbContext> options)
            : base(options)
        {
        }

        public DbSet<LedgerItem> Items => Set<LedgerItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<LedgerItem>().ToTable("LedgerItems").HasKey(e => e.Id);
        }
    }

    [Fact]
    public async Task UseTransactionAsync_WithUnmaterializedDeferredContext_ShouldMaterializeAsynchronouslyAndAlignClosedDbContextConnection()
    {
        string connectionString = $"Data Source=ef_deferred_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();
        await using (SqliteCommand setupCmd = keepAlive.CreateCommand())
        {
            setupCmd.CommandText = "CREATE TABLE LedgerItems (Id INTEGER PRIMARY KEY, Code TEXT NOT NULL);";
            await setupCmd.ExecuteNonQueryAsync();
        }

        int connectionsOpened = 0;
        var manager = new TransactionManager(new DelegateDbConnectionFactory(async ct =>
        {
            Interlocked.Increment(ref connectionsOpened);
            var conn = new SqliteConnection(connectionString);
            await conn.OpenAsync(ct);
            return conn;
        }));

        await using var separateClosedConnection = new SqliteConnection(connectionString);
        DbContextOptions<LedgerDbContext> efOptions = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseSqlite(separateClosedConnection)
            .Options;

        await manager.ExecuteAsync(async context =>
        {
            var deferred = (IDeferredTransactionContext)context;
            deferred.IsMaterialized.Should().BeFalse();
            connectionsOpened.Should().Be(0);

            await using var dbContext = new LedgerDbContext(efOptions);
            await dbContext.UseTransactionAsync(context, context.CancellationToken);

            deferred.IsMaterialized.Should().BeTrue();
            connectionsOpened.Should().Be(1);
            dbContext.Database.GetDbConnection().Should().BeSameAs(context.Connection);
            dbContext.Database.CurrentTransaction!.GetDbTransaction().Should().BeSameAs(context.Transaction);

            dbContext.Items.Add(new LedgerItem { Id = 1, Code = "TX-EF-01" });
            await dbContext.SaveChangesAsync(context.CancellationToken);
        }, TransactionOptions.Deferred);

        await using SqliteCommand verifyCmd = keepAlive.CreateCommand();
        verifyCmd.CommandText = "SELECT COUNT(*) FROM LedgerItems WHERE Code = 'TX-EF-01';";
        long count = (long)(await verifyCmd.ExecuteScalarAsync())!;
        count.Should().Be(1L);
    }

    [Fact]
    public async Task UseTransactionAsync_WhenDbContextHoldsDifferentOpenConnection_ShouldThrowInvalidOperationException()
    {
        string connectionString = $"Data Source=ef_mismatch_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();

        await using var openDbContextConnection = new SqliteConnection(connectionString);
        await openDbContextConnection.OpenAsync();

        DbContextOptions<LedgerDbContext> efOptions = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseSqlite(openDbContextConnection)
            .Options;

        var manager = new TransactionManager(new DelegateDbConnectionFactory(async ct =>
        {
            var txConn = new SqliteConnection(connectionString);
            await txConn.OpenAsync(ct);
            return txConn;
        }));

        await using var dbContext = new LedgerDbContext(efOptions);
        await using ITransaction tx = await manager.BeginAsync();

        Func<Task> act = () => dbContext.UseTransactionAsync(tx.Context);
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*different open DbConnection*Configure the DbContext to share the ambient connection*");
    }
}
