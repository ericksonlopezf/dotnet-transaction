// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using EricksonLopez.Transaction.Dapper;
using EricksonLopez.Transaction.Result;
using Microsoft.Data.Sqlite;
using Xunit;
using ResultInstance = EricksonLopez.Result.Result;

namespace EricksonLopez.Transaction.IntegrationTests;

public sealed class TransactionIntegrationTests
{
    private readonly IDbConnectionFactory _connectionFactory;

    public TransactionIntegrationTests()
    {
        // Using in-memory SQLite connection for isolated, deterministic relational database testing
        _connectionFactory = new DelegateDbConnectionFactory(async ct =>
        {
            var conn = new SqliteConnection("Data Source=:memory:");
            await conn.OpenAsync(ct);
            return conn;
        });
    }

    [Fact]
    public async Task AtomicExecution_ShouldCommitAllOperationsTogether()
    {
        var manager = new TransactionManager(_connectionFactory);

        await manager.ExecuteAsync(async context =>
        {
            await context.ExecuteAsync("CREATE TABLE accounts (id INT PRIMARY KEY, balance REAL);");
            await context.ExecuteAsync("INSERT INTO accounts VALUES (1, 1000.00);");
            await context.ExecuteAsync("INSERT INTO accounts VALUES (2, 500.00);");

            // Transfer 200 from account 1 to account 2
            await context.ExecuteAsync("UPDATE accounts SET balance = balance - 200 WHERE id = 1;");
            await context.ExecuteAsync("UPDATE accounts SET balance = balance + 200 WHERE id = 2;");

            double bal1 = await context.ExecuteScalarAsync<double>("SELECT balance FROM accounts WHERE id = 1;");
            double bal2 = await context.ExecuteScalarAsync<double>("SELECT balance FROM accounts WHERE id = 2;");

            bal1.Should().Be(800.00);
            bal2.Should().Be(700.00);
        });
    }

    [Fact]
    public async Task AtomicExecution_WhenExceptionOccurs_ShouldRollbackAllChanges()
    {
        await using var sharedConn = new SqliteConnection("Data Source=:memory:");
        await sharedConn.OpenAsync();

        await using (var setupCmd = sharedConn.CreateCommand())
        {
            setupCmd.CommandText = "CREATE TABLE orders (id INT PRIMARY KEY, amount REAL);";
            await setupCmd.ExecuteNonQueryAsync();
        }

        var manager = new TransactionManager(new DelegateDbConnectionFactory(() => sharedConn));
        var options = new TransactionOptions { OwnsConnection = false };

        var act = () => manager.ExecuteAsync(async context =>
        {
            await context.ExecuteAsync("INSERT INTO orders VALUES (1, 250.00);");

            // Simulated business failure during multi-entity operation
            throw new InvalidOperationException("Payment processing failed");
        }, options);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Payment processing failed");

        await using var verifyCmd = sharedConn.CreateCommand();
        verifyCmd.CommandText = "SELECT COUNT(*) FROM orders;";
        long rowCount = (long)(await verifyCmd.ExecuteScalarAsync())!;
        rowCount.Should().Be(0);
    }

    [Fact]
    public async Task ResultPattern_MultiEntitySave_WhenFailure_ShouldRollbackCompletely()
    {
        await using var sharedConn = new SqliteConnection("Data Source=:memory:");
        await sharedConn.OpenAsync();

        await using (var setupCmd = sharedConn.CreateCommand())
        {
            setupCmd.CommandText = "CREATE TABLE inventory (sku TEXT PRIMARY KEY, qty INT);";
            await setupCmd.ExecuteNonQueryAsync();
        }

        var manager = new TransactionManager(new DelegateDbConnectionFactory(() => sharedConn));
        var options = new TransactionOptions { OwnsConnection = false };
        var validationError = Error.Validation("INVALID_INVENTORY", "Insufficient stock remaining.");

        ResultInstance result = await manager.ExecuteResultAsync(async context =>
        {
            await context.ExecuteAsync("INSERT INTO inventory VALUES ('ITEM-1', 10);");

            // Business condition fails
            return ResultInstance.Failure(validationError);
        }, options);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(validationError);

        await using var verifyCmd = sharedConn.CreateCommand();
        verifyCmd.CommandText = "SELECT COUNT(*) FROM inventory;";
        long rowCount = (long)(await verifyCmd.ExecuteScalarAsync())!;
        rowCount.Should().Be(0);
    }

    [Fact]
    public async Task NestedSavepoint_WhenInnerScopeFailsAndIsCaught_ShouldPreserveOuterChangesAndDiscardInnerChanges()
    {
        await using var sharedConn = new SqliteConnection("Data Source=:memory:");
        await sharedConn.OpenAsync();

        await using (var setupCmd = sharedConn.CreateCommand())
        {
            setupCmd.CommandText = "CREATE TABLE ledger (id INT PRIMARY KEY, entry TEXT);";
            await setupCmd.ExecuteNonQueryAsync();
        }

        var manager = new TransactionManager(new DelegateDbConnectionFactory(() => sharedConn));
        var outerOptions = new TransactionOptions { OwnsConnection = false };

        await manager.ExecuteAsync(async outerContext =>
        {
            await outerContext.ExecuteAsync("INSERT INTO ledger VALUES (1, 'PrimaryEntry');");

            try
            {
                await manager.ExecuteAsync(async innerContext =>
                {
                    await innerContext.ExecuteAsync("INSERT INTO ledger VALUES (2, 'OptionalBonusEntry');");
                    throw new InvalidOperationException("Bonus subsystem rejected entry");
                }, new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint });
            }
            catch (InvalidOperationException)
            {
                // Partial failure recovered via savepoint rollback
            }

            await outerContext.ExecuteAsync("INSERT INTO ledger VALUES (3, 'AuditTrailEntry');");
        }, outerOptions);

        await using var verifyCmd = sharedConn.CreateCommand();
        verifyCmd.CommandText = "SELECT COUNT(*) FROM ledger;";
        long count = (long)(await verifyCmd.ExecuteScalarAsync())!;
        count.Should().Be(2);
    }

    private sealed class OutboxFlushEnlistment : ITransactionEnlistment
    {
        private readonly string _eventPayload;
        private readonly bool _throwOnFlush;
        public bool PostCommitSignaled { get; private set; }

        public OutboxFlushEnlistment(string eventPayload, bool throwOnFlush = false)
        {
            _eventPayload = eventPayload;
            _throwOnFlush = throwOnFlush;
        }

        public async Task BeforeCommitAsync(ITransactionContext context, System.Threading.CancellationToken cancellationToken = default)
        {
            if (_throwOnFlush)
            {
                throw new InvalidOperationException("Outbox serialization failed");
            }

            await context.ExecuteAsync(
                "INSERT INTO outbox_messages (id, payload) VALUES (@Id, @Payload);",
                new { Id = context.TransactionId.ToString(), Payload = _eventPayload },
                cancellationToken: cancellationToken);
        }

        public Task AfterCommitAsync(ITransactionContext context, System.Threading.CancellationToken cancellationToken = default)
        {
            PostCommitSignaled = true;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task TransactionalOutboxEnlistment_ShouldAtomicallyCommitOrRollbackDomainAndOutboxRecords()
    {
        await using var sharedConn = new SqliteConnection("Data Source=:memory:");
        await sharedConn.OpenAsync();

        await using (var setupCmd = sharedConn.CreateCommand())
        {
            setupCmd.CommandText = @"
                CREATE TABLE invoices (id INT PRIMARY KEY, total REAL);
                CREATE TABLE outbox_messages (id TEXT PRIMARY KEY, payload TEXT);";
            await setupCmd.ExecuteNonQueryAsync();
        }

        var manager = new TransactionManager(new DelegateDbConnectionFactory(() => sharedConn));
        var options = new TransactionOptions { OwnsConnection = false };

        // 1. When Outbox BeforeCommitAsync fails -> both invoice and outbox row are rolled back
        var failingOutbox = new OutboxFlushEnlistment("InvoiceCreated:1", throwOnFlush: true);
        Func<Task> failAct = () => manager.ExecuteAsync(async context =>
        {
            context.Enlist(failingOutbox);
            await context.ExecuteAsync("INSERT INTO invoices VALUES (1, 500.00);");
        }, options);

        var commitEx = await failAct.Should().ThrowAsync<Exceptions.TransactionCommitException>();
        commitEx.Which.IsAmbiguous.Should().BeFalse();
        commitEx.Which.InnerException.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Be("Outbox serialization failed");
        failingOutbox.PostCommitSignaled.Should().BeFalse();

        // 2. When Outbox BeforeCommitAsync succeeds -> both invoice and outbox row are committed together
        var succeedingOutbox = new OutboxFlushEnlistment("InvoiceCreated:2", throwOnFlush: false);
        await manager.ExecuteAsync(async context =>
        {
            context.Enlist(succeedingOutbox);
            await context.ExecuteAsync("INSERT INTO invoices VALUES (2, 750.00);");
        }, options);

        succeedingOutbox.PostCommitSignaled.Should().BeTrue();

        await using var verifyCmd = sharedConn.CreateCommand();
        verifyCmd.CommandText = "SELECT COUNT(*) FROM invoices;";
        ((long)(await verifyCmd.ExecuteScalarAsync())!).Should().Be(1);

        verifyCmd.CommandText = "SELECT COUNT(*) FROM outbox_messages;";
        ((long)(await verifyCmd.ExecuteScalarAsync())!).Should().Be(1);
    }

    [Fact]
    public async Task ParameterlessExecuteResultAsync_WithRealTransactionManager_ShouldPopulateCurrentContext()
    {
        var manager = new TransactionManager(_connectionFactory);

        Result<int> result = await manager.ExecuteResultAsync(async () =>
        {
            ITransactionContext? ambient = manager.CurrentContext;
            ambient.Should().NotBeNull();
            await ambient!.ExecuteAsync("CREATE TABLE ambient_check (id INT PRIMARY KEY); INSERT INTO ambient_check VALUES (42);");
            int val = await ambient.ExecuteScalarAsync<int>("SELECT id FROM ambient_check;");
            return Result<int>.Success(val);
        });

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(42);
        manager.CurrentContext.Should().BeNull();
    }

    private sealed record CreateOrderCommand(int OrderId)
        : EricksonLopez.Mediator.IRequest<ResultInstance>, EricksonLopez.Transaction.Mediator.ITransactionalCommand, EricksonLopez.Transaction.Mediator.ITransactionalCommandOptions
    {
        public TransactionOptions TransactionOptions => new() { OwnsConnection = false };
    }

    private readonly struct DelegateNextContinuation<TResponse>(Func<ValueTask<TResponse>> callback)
        : EricksonLopez.Mediator.INext<TResponse>
    {
        public ValueTask<TResponse> InvokeAsync() => callback();
    }

    [Fact]
    public async Task MediatorPipelineBehavior_WithRealTransactionManager_ShouldPropagateCurrentContextToHandlerAndCommitOrRollback()
    {
        await using var sharedConn = new SqliteConnection("Data Source=:memory:");
        await sharedConn.OpenAsync();

        await using (var setupCmd = sharedConn.CreateCommand())
        {
            setupCmd.CommandText = "CREATE TABLE mediator_orders (id INT PRIMARY KEY);";
            await setupCmd.ExecuteNonQueryAsync();
        }

        var asyncFactory = new DelegateDbConnectionFactory(async _ =>
        {
            await Task.Yield();
            return sharedConn;
        });

        var manager = new TransactionManager(asyncFactory);
        var behavior = new EricksonLopez.Transaction.Mediator.TransactionPipelineBehavior<CreateOrderCommand, ResultInstance>(manager);

        // 1. Handler observes non-null CurrentContext via BeginAsync and returns Success -> commits row
        var successNext = new DelegateNextContinuation<ResultInstance>(async () =>
        {
            ITransactionContext? ctx = manager.CurrentContext;
            ctx.Should().NotBeNull();
            await ctx!.ExecuteAsync("INSERT INTO mediator_orders VALUES (101);");
            return ResultInstance.Success();
        });

        ResultInstance outcome1 = await behavior.Handle(new CreateOrderCommand(101), successNext, System.Threading.CancellationToken.None);
        outcome1.IsSuccess.Should().BeTrue();
        manager.CurrentContext.Should().BeNull();

        // 2. Handler observes non-null CurrentContext via BeginAsync and returns Failure -> rolls back row
        var failureNext = new DelegateNextContinuation<ResultInstance>(async () =>
        {
            ITransactionContext? ctx = manager.CurrentContext;
            ctx.Should().NotBeNull();
            await ctx!.ExecuteAsync("INSERT INTO mediator_orders VALUES (102);");
            return ResultInstance.Failure(Error.Validation("ORDER_INVALID", "Invalid order"));
        });

        ResultInstance outcome2 = await behavior.Handle(new CreateOrderCommand(102), failureNext, System.Threading.CancellationToken.None);
        outcome2.IsFailure.Should().BeTrue();
        manager.CurrentContext.Should().BeNull();

        await using var verifyCmd = sharedConn.CreateCommand();
        verifyCmd.CommandText = "SELECT COUNT(*) FROM mediator_orders;";
        ((long)(await verifyCmd.ExecuteScalarAsync())!).Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentTransactions_WithSeparateManagers_ShouldIsolateAmbientContext()
    {
        var sharedManager = new TransactionManager(_connectionFactory);

        Task[] workerTasks = Enumerable.Range(1, 8).Select(workerId => Task.Run(async () =>
        {
            var dedicatedManager = new TransactionManager(_connectionFactory);

            await dedicatedManager.ExecuteAsync(async dedicatedCtx =>
            {
                Guid expectedDedicatedId = dedicatedCtx.TransactionId;
                dedicatedManager.CurrentContext.Should().BeSameAs(dedicatedCtx);
                sharedManager.CurrentContext.Should().BeNull();

                await Task.Yield();

                await sharedManager.ExecuteAsync(async sharedCtx =>
                {
                    Guid expectedSharedId = sharedCtx.TransactionId;
                    expectedSharedId.Should().NotBe(expectedDedicatedId);

                    await sharedCtx.ExecuteAsync($"CREATE TABLE worker_{workerId} (id INT PRIMARY KEY); INSERT INTO worker_{workerId} VALUES ({workerId});");
                    await Task.Delay(5);

                    sharedManager.CurrentContext.Should().BeSameAs(sharedCtx);
                    sharedManager.CurrentContext!.TransactionId.Should().Be(expectedSharedId);
                    dedicatedManager.CurrentContext.Should().BeSameAs(dedicatedCtx);
                    dedicatedManager.CurrentContext!.TransactionId.Should().Be(expectedDedicatedId);
                });

                dedicatedManager.CurrentContext.Should().BeSameAs(dedicatedCtx);
                sharedManager.CurrentContext.Should().BeNull();
            });

            dedicatedManager.CurrentContext.Should().BeNull();
        })).ToArray();

        await Task.WhenAll(workerTasks);
        sharedManager.CurrentContext.Should().BeNull();
    }

    [Fact]
    public async Task RollbackOnly_WhenSet_ShouldPreventCommitAndRollback()
    {
        await using var sharedConn = new SqliteConnection("Data Source=:memory:");
        await sharedConn.OpenAsync();

        await using (var setupCmd = sharedConn.CreateCommand())
        {
            setupCmd.CommandText = "CREATE TABLE rollback_only_items (id INT PRIMARY KEY);";
            await setupCmd.ExecuteNonQueryAsync();
        }

        var manager = new TransactionManager(new DelegateDbConnectionFactory(() => sharedConn));
        var options = new TransactionOptions { OwnsConnection = false };

        Func<Task> act = () => manager.ExecuteAsync(async context =>
        {
            await context.ExecuteAsync("INSERT INTO rollback_only_items VALUES (1);");
            context.SetRollbackOnly("Domain invariant violated");
        }, options);

        var ex = await act.Should().ThrowAsync<Exceptions.TransactionCommitException>()
            .WithMessage("*marked rollback-only*");
        ex.Which.IsAmbiguous.Should().BeFalse();

        await using var verifyCmd = sharedConn.CreateCommand();
        verifyCmd.CommandText = "SELECT COUNT(*) FROM rollback_only_items;";
        long count = (long)(await verifyCmd.ExecuteScalarAsync())!;
        count.Should().Be(0);
    }
}


