// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Dapper;
using EricksonLopez.Mediator;
using EricksonLopez.Result;
using EricksonLopez.Transaction.Dapper;
using EricksonLopez.Transaction.EntityFrameworkCore;
using EricksonLopez.Transaction.Exceptions;
using EricksonLopez.Transaction.Mediator;
using EricksonLopez.Transaction.Resilience;
using EricksonLopez.Transaction.Result;
using EricksonLopez.Transaction.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Polly;
using Polly.Retry;
using Xunit;
using ResultInstance = EricksonLopez.Result.Result;

namespace EricksonLopez.Transaction.IntegrationTests;

public sealed class EnterpriseScenariosTests
{
    private sealed class InventoryStock
    {
        public int SkuId { get; set; }
        public int AvailableUnits { get; set; }
    }

    private sealed class BillingInventoryDbContext : DbContext
    {
        public BillingInventoryDbContext(DbContextOptions<BillingInventoryDbContext> options)
            : base(options)
        {
        }

        public DbSet<InventoryStock> Stocks => Set<InventoryStock>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<InventoryStock>().ToTable("inventory_stocks").HasKey(s => s.SkuId);
        }
    }

    private sealed class OutboxEnlistment : ITransactionEnlistment
    {
        private readonly string _eventType;
        private readonly string _payload;
        private readonly bool _failOnInsert;

        public OutboxEnlistment(string eventType, string payload, bool failOnInsert = false)
        {
            _eventType = eventType;
            _payload = payload;
            _failOnInsert = failOnInsert;
        }

        public async Task BeforeCommitAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            if (_failOnInsert)
            {
                throw new InvalidOperationException("Outbox persistence rejected.");
            }

            await context.ExecuteAsync(
                "INSERT INTO outbox_messages (event_type, payload) VALUES (@EventType, @Payload);",
                new { EventType = _eventType, Payload = _payload },
                cancellationToken: cancellationToken);
        }
    }

    [Fact]
    public async Task ScenarioA_DoubleEntryAccountingWithExecuteResultAsync_ShouldNeverPersistUnbalancedEntries()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"scenario_a_{Guid.NewGuid():N}.db");
        try
        {
            string cs = $"Data Source={dbPath};Pooling=False";
            await using (var setupConn = new SqliteConnection(cs))
            {
                await setupConn.OpenAsync();
                await setupConn.ExecuteAsync(@"
                    CREATE TABLE journal_entries (id INTEGER PRIMARY KEY, reference TEXT NOT NULL);
                    CREATE TABLE journal_lines (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        entry_id INTEGER NOT NULL,
                        side TEXT NOT NULL,
                        amount REAL NOT NULL CHECK (amount > 0)
                    );");
            }

            var manager = new TransactionManager(new SqliteConnectionFactory(cs));

            // 1. Functional validation failure after inserting debit -> automatic rollback
            ResultInstance unbalanced = await manager.ExecuteResultAsync(async ctx =>
            {
                await ctx.ExecuteAsync("INSERT INTO journal_entries (id, reference) VALUES (1, 'JE-UNBALANCED');");
                await ctx.ExecuteAsync("INSERT INTO journal_lines (entry_id, side, amount) VALUES (1, 'DEBIT', 500.0);");
                return ResultInstance.Failure(Error.Validation("UnbalancedEntry", "Debits (500) != Credits (450)."));
            }, TransactionOptions.Serializable);

            unbalanced.IsFailure.Should().BeTrue();

            // 2. Constraint violation CHECK (amount > 0) on second line -> automatic rollback
            await Assert.ThrowsAnyAsync<SqliteException>(() => manager.ExecuteResultAsync(async ctx =>
            {
                await ctx.ExecuteAsync("INSERT INTO journal_entries (id, reference) VALUES (2, 'JE-CHECK-FAIL');");
                await ctx.ExecuteAsync("INSERT INTO journal_lines (entry_id, side, amount) VALUES (2, 'DEBIT', 100.0);");
                await ctx.ExecuteAsync("INSERT INTO journal_lines (entry_id, side, amount) VALUES (2, 'CREDIT', -100.0);");
                return ResultInstance.Success();
            }, TransactionOptions.Serializable));

            await using (var verifyZero = new SqliteConnection(cs))
            {
                await verifyZero.OpenAsync();
                (await verifyZero.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM journal_entries;")).Should().Be(0L);
                (await verifyZero.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM journal_lines;")).Should().Be(0L);
            }

            // 3. Balanced double-entry commit -> durable debit == credit
            ResultInstance balanced = await manager.ExecuteResultAsync(async ctx =>
            {
                await ctx.ExecuteAsync("INSERT INTO journal_entries (id, reference) VALUES (3, 'JE-BALANCED-003');");
                await ctx.ExecuteAsync("INSERT INTO journal_lines (entry_id, side, amount) VALUES (3, 'DEBIT', 1250.0);");
                await ctx.ExecuteAsync("INSERT INTO journal_lines (entry_id, side, amount) VALUES (3, 'CREDIT', 1250.0);");
                return ResultInstance.Success();
            }, TransactionOptions.Serializable);

            balanced.IsSuccess.Should().BeTrue();

            await using (var verifyBalanced = new SqliteConnection(cs))
            {
                await verifyBalanced.OpenAsync();
                double netBalance = await verifyBalanced.ExecuteScalarAsync<double>(
                    "SELECT SUM(CASE WHEN side = 'DEBIT' THEN amount ELSE -amount END) FROM journal_lines WHERE entry_id = 3;");
                netBalance.Should().Be(0.0d);
            }
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task ScenarioB_HybridDapperEfCoreOptionalSavepointAndTransactionalOutbox_ShouldPreserveAtomicity()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"scenario_b_{Guid.NewGuid():N}.db");
        try
        {
            string cs = $"Data Source={dbPath};Pooling=False";
            await using (var setupConn = new SqliteConnection(cs))
            {
                await setupConn.OpenAsync();
                await setupConn.ExecuteAsync(@"
                    CREATE TABLE fiscal_invoices (id INTEGER PRIMARY KEY, fiscal_number TEXT UNIQUE NOT NULL, total REAL NOT NULL);
                    CREATE TABLE inventory_stocks (SkuId INTEGER PRIMARY KEY, AvailableUnits INTEGER NOT NULL);
                    CREATE TABLE loyalty_points (invoice_id INTEGER PRIMARY KEY, points INTEGER NOT NULL);
                    CREATE TABLE outbox_messages (id INTEGER PRIMARY KEY AUTOINCREMENT, event_type TEXT NOT NULL, payload TEXT NOT NULL);
                    INSERT INTO inventory_stocks (SkuId, AvailableUnits) VALUES (10, 50);");
            }

            var manager = new TransactionManager(new SqliteConnectionFactory(cs));

            // Path 1: Non-critical promotional loyalty savepoint fails and is caught; invoice + EF stock + Outbox commit atomically
            await manager.ExecuteAsync(async ctx =>
            {
                await ctx.ExecuteAsync(
                    "INSERT INTO fiscal_invoices (id, fiscal_number, total) VALUES (1, 'NCF-B0100000001', 2500.0);");

                DbContextOptions<BillingInventoryDbContext> efOpts = new DbContextOptionsBuilder<BillingInventoryDbContext>()
                    .UseSqlite(ctx.Connection)
                    .Options;
                await using (var db = new BillingInventoryDbContext(efOpts))
                {
                    await db.UseTransactionAsync(ctx, ctx.CancellationToken);
                    InventoryStock stock = await db.Stocks.SingleAsync(s => s.SkuId == 10, ctx.CancellationToken);
                    stock.AvailableUnits -= 5;
                    await db.SaveChangesAsync(ctx.CancellationToken);
                }

                try
                {
                    await manager.ExecuteAsync(async spCtx =>
                    {
                        await spCtx.ExecuteAsync("INSERT INTO loyalty_points (invoice_id, points) VALUES (1, 250);");
                        throw new InvalidOperationException("Promotional campaign expired");
                    }, new TransactionOptions { NestedBehavior = NestedTransactionBehavior.UseSavepoint });
                }
                catch (InvalidOperationException)
                {
                    // Promotional failure isolated to savepoint
                }

                ctx.Enlist(new OutboxEnlistment("InvoiceIssued", "{\"invoiceId\":1}"));
            });

            // Path 2: Outbox BeforeCommit fails -> Dapper invoice #2 AND EF Core stock deduction roll back 100%
            await Assert.ThrowsAsync<TransactionCommitException>(() => manager.ExecuteAsync(async ctx =>
            {
                await ctx.ExecuteAsync(
                    "INSERT INTO fiscal_invoices (id, fiscal_number, total) VALUES (2, 'NCF-B0100000002', 900.0);");

                DbContextOptions<BillingInventoryDbContext> efOpts = new DbContextOptionsBuilder<BillingInventoryDbContext>()
                    .UseSqlite(ctx.Connection)
                    .Options;
                await using (var db = new BillingInventoryDbContext(efOpts))
                {
                    await db.UseTransactionAsync(ctx, ctx.CancellationToken);
                    InventoryStock stock = await db.Stocks.SingleAsync(s => s.SkuId == 10, ctx.CancellationToken);
                    stock.AvailableUnits -= 20;
                    await db.SaveChangesAsync(ctx.CancellationToken);
                }

                ctx.Enlist(new OutboxEnlistment("InvoiceIssued", "{\"invoiceId\":2}", failOnInsert: true));
            }));

            await using var checkConn = new SqliteConnection(cs);
            await checkConn.OpenAsync();
            (await checkConn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM fiscal_invoices;")).Should().Be(1L);
            (await checkConn.ExecuteScalarAsync<long>("SELECT AvailableUnits FROM inventory_stocks WHERE SkuId = 10;")).Should().Be(45L);
            (await checkConn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM loyalty_points;")).Should().Be(0L);
            (await checkConn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM outbox_messages;")).Should().Be(1L);
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task ScenarioC_DeferredAcquisitionKdfAuthAndAutonomousFailedLoginAudit_ShouldZeroPoolDuringKdfAndPersistAuditOnRollback()
    {
        var committedStatements = new System.Collections.Concurrent.ConcurrentQueue<string>();
        int connectionsOpened = 0;

        var factory = new DelegateDbConnectionFactory(_ =>
        {
            Interlocked.Increment(ref connectionsOpened);
            return ValueTask.FromResult<DbConnection>(new ScenarioMvccConnection(committedStatements));
        });

        var manager = new TransactionManager(factory);
        var autonomous = new AutonomousTransactionRunner(manager);

        // Early pre-DB rejection (e.g., anti-bot / breached-token pre-check) -> 0 connections opened!
        ResultInstance preCheckFailed = await manager.ExecuteResultAsync(ctx =>
        {
            ((IDeferredTransactionContext)ctx).IsMaterialized.Should().BeFalse();
            return Task.FromResult(ResultInstance.Failure(Error.Validation("RATE_LIMITED", "Pre-DB rejection")));
        }, TransactionOptions.Deferred);

        preCheckFailed.IsFailure.Should().BeTrue();
        connectionsOpened.Should().Be(0);

        // Full failed-password flow: KDF before DB (0 connections), materialize to stage session, autonomous lockout commit, outer rollback
        ResultInstance loginResult = await manager.ExecuteResultAsync(async ctx =>
        {
            var deferred = (IDeferredTransactionContext)ctx;
            deferred.IsMaterialized.Should().BeFalse();
            connectionsOpened.Should().Be(0);

            // Step 1: Simulated Argon2id KDF before DB touch
            await Task.Yield();
            connectionsOpened.Should().Be(0);

            // Step 2: Materialize main transaction and stage provisional session row (which must roll back)
            await using (DbCommand stageSession = ctx.Connection.CreateCommand())
            {
                stageSession.Transaction = ctx.Transaction;
                stageSession.CommandText = "INSERT INTO user_sessions (session_id, user_id) VALUES ('sess-temp', 1);";
                await stageSession.ExecuteNonQueryAsync(ctx.CancellationToken);
            }

            deferred.IsMaterialized.Should().BeTrue();
            connectionsOpened.Should().Be(1);

            // Step 3: Password mismatch -> record durable lockout & security event via autonomous runner, then fail main transaction
            await autonomous.ExecuteAsync(async (autoCtx, ct) =>
            {
                autoCtx.Connection.Should().NotBeSameAs(ctx.Connection);
                await using (DbCommand incCmd = autoCtx.Connection.CreateCommand())
                {
                    incCmd.Transaction = autoCtx.Transaction;
                    incCmd.CommandText = "UPDATE users SET failed_login_attempts = failed_login_attempts + 1 WHERE id = 1;";
                    await incCmd.ExecuteNonQueryAsync(ct);
                }

                await using (DbCommand auditCmd = autoCtx.Connection.CreateCommand())
                {
                    auditCmd.Transaction = autoCtx.Transaction;
                    auditCmd.CommandText = "INSERT INTO security_audit_log (user_id, event_code) VALUES (1, 'INVALID_CREDENTIALS');";
                    await auditCmd.ExecuteNonQueryAsync(ct);
                }
            });

            manager.CurrentContext.Should().BeSameAs(ctx);
            return ResultInstance.Failure(Error.Unauthorized("AUTH_FAILED", "Invalid password"));
        }, TransactionOptions.Deferred);

        loginResult.IsFailure.Should().BeTrue();
        connectionsOpened.Should().Be(2);
        committedStatements.Should().Equal(
            "UPDATE users SET failed_login_attempts = failed_login_attempts + 1 WHERE id = 1;",
            "INSERT INTO security_audit_log (user_id, event_code) VALUES (1, 'INVALID_CREDENTIALS');");
    }

    private sealed class ScenarioMvccConnection : DbConnection
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _committed;
        private ConnectionState _state = ConnectionState.Open;
        public ScenarioMvccConnection(System.Collections.Concurrent.ConcurrentQueue<string> committed) => _committed = committed;
        [AllowNull]
        public override string ConnectionString { get; set; } = "ScenarioMvcc";
        public override string Database => "MvccAuth";
        public override string DataSource => "MvccAuth";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => _state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => _state = ConnectionState.Closed;
        public override void Open() => _state = ConnectionState.Open;
        protected override DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) =>
            new ScenarioMvccTransaction(this, isolationLevel, _committed);
        protected override DbCommand CreateDbCommand() => new ScenarioMvccCommand(this);
    }

    private sealed class ScenarioMvccTransaction : DbTransaction
    {
        private readonly DbConnection _conn;
        private readonly System.Data.IsolationLevel _iso;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _committed;
        public readonly System.Collections.Generic.List<string> Staged = new();

        public ScenarioMvccTransaction(DbConnection conn, System.Data.IsolationLevel iso, System.Collections.Concurrent.ConcurrentQueue<string> committed)
        {
            _conn = conn;
            _iso = iso;
            _committed = committed;
        }

        protected override DbConnection DbConnection => _conn;
        public override System.Data.IsolationLevel IsolationLevel => _iso;
        public override void Commit()
        {
            foreach (string sql in Staged)
            {
                _committed.Enqueue(sql);
            }
            Staged.Clear();
        }
        public override void Rollback() => Staged.Clear();
    }

    private sealed class ScenarioMvccCommand : DbCommand
    {
        private readonly DbConnection _conn;
        public ScenarioMvccCommand(DbConnection conn) => _conn = conn;
        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get => _conn; set { } }
        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override int ExecuteNonQuery()
        {
            ((ScenarioMvccTransaction)DbTransaction!).Staged.Add(CommandText);
            return 1;
        }
        public override object? ExecuteScalar() => 1;
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ScenarioD_AmbiguousCommitFinancialTransfer_ClassifierBlocksBlindRetryAndHandleAmbiguousCommitReconcilesIdempotently()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"scenario_d_{Guid.NewGuid():N}.db");
        try
        {
            string cs = $"Data Source={dbPath};Pooling=False";
            await using (var setupConn = new SqliteConnection(cs))
            {
                await setupConn.OpenAsync();
                await setupConn.ExecuteAsync(@"
                    CREATE TABLE accounts (id INTEGER PRIMARY KEY, balance REAL NOT NULL);
                    CREATE TABLE idempotency_ledger (idempotency_key TEXT PRIMARY KEY, amount REAL NOT NULL);
                    INSERT INTO accounts (id, balance) VALUES (1, 1000.0), (2, 200.0);");
            }

            int dropAckOnFirstCommit = 1;
            var factory = new DelegateDbConnectionFactory(async ct =>
            {
                var inner = new SqliteConnection(cs);
                await inner.OpenAsync(ct);
                return new PostCommitAckDropConnection(inner, () => Interlocked.Exchange(ref dropAckOnFirstCommit, 0) == 1);
            });

            var manager = new TransactionManager(factory);
            const string idempotencyKey = "WIRE-2026-0001";

            // 1. Generic transient retry pipeline MUST NOT blindly retry ambiguous commits!
            var blindTransientPipeline = new ResiliencePipelineBuilder()
                .AddRetry(new RetryStrategyOptions
                {
                    ShouldHandle = new PredicateBuilder().Handle<Exception>(SqliteErrorClassifier.IsTransient),
                    MaxRetryAttempts = 3,
                    Delay = TimeSpan.Zero
                })
                .Build();

            int blindAttempts = 0;
            TransactionCommitException ambiguousCaught = await Assert.ThrowsAsync<TransactionCommitException>(async () =>
            {
                await blindTransientPipeline.ExecuteAsync(async ct =>
                {
                    Interlocked.Increment(ref blindAttempts);
                    await manager.ExecuteAsync(async txCtx =>
                    {
                        await txCtx.ExecuteAsync("UPDATE accounts SET balance = balance - 250.0 WHERE id = 1;");
                        await txCtx.ExecuteAsync("UPDATE accounts SET balance = balance + 250.0 WHERE id = 2;");
                        await txCtx.ExecuteAsync(
                            "INSERT INTO idempotency_ledger (idempotency_key, amount) VALUES (@Key, 250.0);",
                            new { Key = idempotencyKey });
                    }, cancellationToken: ct);
                });
            });

            ambiguousCaught.IsAmbiguous.Should().BeTrue();
            SqliteErrorClassifier.IsTransient(ambiguousCaught).Should().BeFalse();
            blindAttempts.Should().Be(1); // Zero blind retries!

            // 2. Explicit idempotency-reconciling pipeline using PollyTransactionExtensions.HandleAmbiguousCommit()
            Interlocked.Exchange(ref dropAckOnFirstCommit, 1);
            const string secondKey = "WIRE-2026-0002";

            ResiliencePipeline<bool> reconcilingPipeline = new ResiliencePipelineBuilder<bool>()
                .AddRetry(new RetryStrategyOptions<bool>
                {
                    ShouldHandle = new PredicateBuilder<bool>().HandleAmbiguousCommit(),
                    MaxRetryAttempts = 1,
                    Delay = TimeSpan.Zero
                })
                .Build();

            bool reconciled = await reconcilingPipeline.ExecuteAsync(async ct =>
            {
                return await manager.ExecuteAsync(async txCtx =>
                {
                    long alreadyApplied = await txCtx.ExecuteScalarAsync<long>(
                        "SELECT COUNT(*) FROM idempotency_ledger WHERE idempotency_key = @Key;",
                        new { Key = secondKey });

                    if (alreadyApplied > 0)
                    {
                        return true;
                    }

                    await txCtx.ExecuteAsync("UPDATE accounts SET balance = balance - 150.0 WHERE id = 1;");
                    await txCtx.ExecuteAsync("UPDATE accounts SET balance = balance + 150.0 WHERE id = 2;");
                    await txCtx.ExecuteAsync(
                        "INSERT INTO idempotency_ledger (idempotency_key, amount) VALUES (@Key, 150.0);",
                        new { Key = secondKey });
                    return true;
                }, cancellationToken: ct);
            });

            reconciled.Should().BeTrue();

            await using var verifyConn = new SqliteConnection(cs);
            await verifyConn.OpenAsync();
            // Initial 1000 - 250 (WIRE-1) - 150 (WIRE-2) = 600; Initial 200 + 250 + 150 = 600 (zero duplicate debit!)
            (await verifyConn.ExecuteScalarAsync<double>("SELECT balance FROM accounts WHERE id = 1;")).Should().Be(600.0d);
            (await verifyConn.ExecuteScalarAsync<double>("SELECT balance FROM accounts WHERE id = 2;")).Should().Be(600.0d);
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task ScenarioF_MediatorCqrsSixCommandVariants_ShouldHonorAllCommitRollbackDeferredManualAndEnlistmentContracts()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"scenario_f_{Guid.NewGuid():N}.db");
        try
        {
            string cs = $"Data Source={dbPath};Pooling=False";
            await using (var setupConn = new SqliteConnection(cs))
            {
                await setupConn.OpenAsync();
                await setupConn.ExecuteAsync("CREATE TABLE cqrs_events (code TEXT NOT NULL);");
            }

            var enlistmentCounter = new GlobalEnlistmentTracker();
            var services = new ServiceCollection();
            services.AddSqliteTransaction(cs);
            services.AddSingleton<ITransactionEnlistment>(enlistmentCounter);
            services.AddTransactionPipelineBehavior();

            await using ServiceProvider provider = services.BuildServiceProvider();

            // 1. Standard ICommand<Result<Guid>> (commits on Success, rolls back on Failure)
            await using (AsyncServiceScope s1 = provider.CreateAsyncScope())
            {
                var mgr = s1.ServiceProvider.GetRequiredService<ITransactionManager>();
                var b1 = s1.ServiceProvider.GetRequiredService<IPipelineBehavior<StandardOrderCommand, Result<Guid>>>();

                Result<Guid> ok = await b1.Handle(
                    new StandardOrderCommand(ShouldSucceed: true),
                    new Continuation<Result<Guid>>(async () =>
                    {
                        await mgr.CurrentContext!.ExecuteAsync("INSERT INTO cqrs_events VALUES ('STD_OK');");
                        return Result<Guid>.Success(Guid.NewGuid());
                    }),
                    CancellationToken.None);
                ok.IsSuccess.Should().BeTrue();

                Result<Guid> fail = await b1.Handle(
                    new StandardOrderCommand(ShouldSucceed: false),
                    new Continuation<Result<Guid>>(async () =>
                    {
                        await mgr.CurrentContext!.ExecuteAsync("INSERT INTO cqrs_events VALUES ('STD_ROLLED_BACK');");
                        return Result<Guid>.Failure(Error.Validation("V", "fail"));
                    }),
                    CancellationToken.None);
                fail.IsFailure.Should().BeTrue();
            }

            // 2. ICommitOnFailureCommand (commits on Failure unless SetRollbackOnly is called!)
            await using (AsyncServiceScope s2 = provider.CreateAsyncScope())
            {
                var mgr = s2.ServiceProvider.GetRequiredService<ITransactionManager>();
                var b2 = s2.ServiceProvider.GetRequiredService<IPipelineBehavior<AuditOnFailureCommand, ResultInstance>>();

                await b2.Handle(
                    new AuditOnFailureCommand(),
                    new Continuation<ResultInstance>(async () =>
                    {
                        await mgr.CurrentContext!.ExecuteAsync("INSERT INTO cqrs_events VALUES ('COMMIT_ON_FAIL_KEPT');");
                        return ResultInstance.Failure(Error.Validation("V", "keep audit"));
                    }),
                    CancellationToken.None);

                await b2.Handle(
                    new AuditOnFailureCommand(),
                    new Continuation<ResultInstance>(async () =>
                    {
                        await mgr.CurrentContext!.ExecuteAsync("INSERT INTO cqrs_events VALUES ('POISONED_OVERRIDDEN');");
                        mgr.CurrentContext!.SetRollbackOnly("security override");
                        return ResultInstance.Failure(Error.Validation("V", "abort"));
                    }),
                    CancellationToken.None);
            }

            // 3. IConditionalCommitCommand<Result<string>>
            await using (AsyncServiceScope s3 = provider.CreateAsyncScope())
            {
                var mgr = s3.ServiceProvider.GetRequiredService<ITransactionManager>();
                var b3 = s3.ServiceProvider.GetRequiredService<IPipelineBehavior<SelectiveCommitCommand, Result<string>>>();

                await b3.Handle(
                    new SelectiveCommitCommand(),
                    new Continuation<Result<string>>(async () =>
                    {
                        await mgr.CurrentContext!.ExecuteAsync("INSERT INTO cqrs_events VALUES ('CONDITIONAL_KEPT');");
                        return Result<string>.Failure(Error.Conflict("SOFT_DECLINE", "record decline"));
                    }),
                    CancellationToken.None);
            }

            // 4. IDeferredTransactionalCommand + 5. INonAutoTransactionalCommand + 6. Nested parent->child without duplicate hooks
            int beforeNestedHooks = enlistmentCounter.BeforeCommitCount;
            await using (AsyncServiceScope s4 = provider.CreateAsyncScope())
            {
                var mgr = s4.ServiceProvider.GetRequiredService<ITransactionManager>();
                var uow = s4.ServiceProvider.GetRequiredService<IDeferredTransactionUnitOfWork>();
                var deferredBehavior = s4.ServiceProvider.GetRequiredService<IPipelineBehavior<DeferredAuthCommand, ResultInstance>>();
                var manualBehavior = s4.ServiceProvider.GetRequiredService<IPipelineBehavior<ManualBatchCommand, ResultInstance>>();
                var childBehavior = s4.ServiceProvider.GetRequiredService<IPipelineBehavior<NestedChildCommand, ResultInstance>>();

                await deferredBehavior.Handle(
                    new DeferredAuthCommand(),
                    new Continuation<ResultInstance>(async () =>
                    {
                        uow.HasMaterializedTransaction.Should().BeFalse();
                        await mgr.CurrentContext!.ExecuteAsync("INSERT INTO cqrs_events VALUES ('DEFERRED_PARENT');");
                        uow.HasMaterializedTransaction.Should().BeTrue();

                        await childBehavior.Handle(
                            new NestedChildCommand(NestedTransactionBehavior.JoinExisting),
                            new Continuation<ResultInstance>(async () =>
                            {
                                await mgr.CurrentContext!.ExecuteAsync("INSERT INTO cqrs_events VALUES ('NESTED_JOIN');");
                                return ResultInstance.Success();
                            }),
                            CancellationToken.None);

                        await childBehavior.Handle(
                            new NestedChildCommand(NestedTransactionBehavior.UseSavepoint),
                            new Continuation<ResultInstance>(async () =>
                            {
                                await mgr.CurrentContext!.ExecuteAsync("INSERT INTO cqrs_events VALUES ('NESTED_SAVEPOINT');");
                                return ResultInstance.Success();
                            }),
                            CancellationToken.None);

                        return ResultInstance.Success();
                    }),
                    CancellationToken.None);

                // Exactly 1 BeforeCommit hook invocation for the entire parent + 2 nested children!
                (enlistmentCounter.BeforeCommitCount - beforeNestedHooks).Should().Be(1);

                await manualBehavior.Handle(
                    new ManualBatchCommand(),
                    new Continuation<ResultInstance>(async () =>
                    {
                        mgr.CurrentContext.Should().BeNull();
                        await using ITransaction explicitTx = await uow.BeginExplicitTransactionAsync();
                        await explicitTx.Context.ExecuteAsync("INSERT INTO cqrs_events VALUES ('MANUAL_UOW');");
                        await explicitTx.CommitAsync();
                        return ResultInstance.Success();
                    }),
                    CancellationToken.None);
            }

            await using var checkConn = new SqliteConnection(cs);
            await checkConn.OpenAsync();
            (await checkConn.QueryAsync<string>("SELECT code FROM cqrs_events ORDER BY rowid;")).Should().Equal(
                "STD_OK",
                "COMMIT_ON_FAIL_KEPT",
                "CONDITIONAL_KEPT",
                "DEFERRED_PARENT",
                "NESTED_JOIN",
                "NESTED_SAVEPOINT",
                "MANUAL_UOW");
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task ScenarioG_BatchIngestion10000RowsStreamingAndMidBatchFailureRollback_ShouldBe100PercentAtomic()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"scenario_g_{Guid.NewGuid():N}.db");
        try
        {
            string cs = $"Data Source={dbPath};Pooling=False";
            await using (var setupConn = new SqliteConnection(cs))
            {
                await setupConn.OpenAsync();
                await setupConn.ExecuteAsync("CREATE TABLE ledger_stream (seq INTEGER PRIMARY KEY, amount INTEGER NOT NULL);");
            }

            var manager = new TransactionManager(new SqliteConnectionFactory(cs));

            // 1. Atomic rollback when row #9,999 fails -> 0 persisted rows
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ExecuteAsync(async ctx =>
            {
                for (int i = 1; i <= 10_000; i++)
                {
                    if (i == 9_999)
                    {
                        throw new InvalidOperationException("Corrupted record at row 9,999");
                    }

                    await ctx.ExecuteAsync(
                        "INSERT INTO ledger_stream (seq, amount) VALUES (@Seq, @Amount);",
                        new { Seq = i, Amount = i * 10 });
                }
            }));

            await using (var verifyZero = new SqliteConnection(cs))
            {
                await verifyZero.OpenAsync();
                (await verifyZero.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM ledger_stream;")).Should().Be(0L);
            }

            // 2. Full 10,000-row batch commit + streaming verification via ExecuteReaderAsync & QueryMultipleAsync
            using var callerCts = new CancellationTokenSource();
            await manager.ExecuteAsync(async ctx =>
            {
                for (int i = 1; i <= 10_000; i++)
                {
                    await ctx.ExecuteAsync(
                        "INSERT INTO ledger_stream (seq, amount) VALUES (@Seq, @Amount);",
                        new { Seq = i, Amount = 10 });
                }

                long streamedRows = 0;
                long streamedSum = 0;
                using (IDataReader reader = await ctx.ExecuteReaderAsync(
                    "SELECT seq, amount FROM ledger_stream ORDER BY seq;",
                    cancellationToken: callerCts.Token))
                {
                    while (reader.Read())
                    {
                        streamedRows++;
                        streamedSum += reader.GetInt64(1);
                    }
                }

                streamedRows.Should().Be(10_000L);
                streamedSum.Should().Be(100_000L);

                using SqlMapper.GridReader grid = await ctx.QueryMultipleAsync(
                    "SELECT COUNT(*) FROM ledger_stream; SELECT SUM(amount) FROM ledger_stream;",
                    cancellationToken: callerCts.Token);
                (await grid.ReadSingleAsync<long>()).Should().Be(10_000L);
                (await grid.ReadSingleAsync<long>()).Should().Be(100_000L);
            }, TransactionOptions.WithTimeout(TimeSpan.FromSeconds(60)), callerCts.Token);
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    private sealed record StandardOrderCommand(bool ShouldSucceed) : ICommand<Result<Guid>>;
    private sealed record AuditOnFailureCommand : ICommand<ResultInstance>, ICommitOnFailureCommand;
    private sealed record SelectiveCommitCommand : ICommand<Result<string>>, IConditionalCommitCommand<Result<string>>
    {
        public bool ShouldCommit(Result<string> response) => response.Error.Code == "SOFT_DECLINE";
    }
    private sealed record DeferredAuthCommand : ICommand<ResultInstance>, IDeferredTransactionalCommand;
    private sealed record ManualBatchCommand : ICommand<ResultInstance>, INonAutoTransactionalCommand;
    private sealed record NestedChildCommand(NestedTransactionBehavior Behavior) : ICommand<ResultInstance>, ITransactionalCommandOptions
    {
        public TransactionOptions TransactionOptions => new() { NestedBehavior = Behavior };
    }

    private readonly struct Continuation<TResponse> : INext<TResponse>
    {
        private readonly Func<ValueTask<TResponse>> _next;
        public Continuation(Func<Task<TResponse>> next) => _next = async () => await next();
        public ValueTask<TResponse> InvokeAsync() => _next();
    }

    private sealed class GlobalEnlistmentTracker : ITransactionEnlistment
    {
        public int BeforeCommitCount;
        public Task BeforeCommitAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref BeforeCommitCount);
            return Task.CompletedTask;
        }
    }

    private sealed class PostCommitAckDropConnection : DbConnection
    {
        private readonly SqliteConnection _inner;
        private readonly Func<bool> _shouldDropAckAfterCommit;

        public PostCommitAckDropConnection(SqliteConnection inner, Func<bool> shouldDropAckAfterCommit)
        {
            _inner = inner;
            _shouldDropAckAfterCommit = shouldDropAckAfterCommit;
        }

        [AllowNull]
        public override string ConnectionString { get => _inner.ConnectionString; set => _inner.ConnectionString = value!; }
        public override string Database => _inner.Database;
        public override string DataSource => _inner.DataSource;
        public override string ServerVersion => _inner.ServerVersion;
        public override ConnectionState State => _inner.State;
        public override void ChangeDatabase(string databaseName) => _inner.ChangeDatabase(databaseName);
        public override void Close() => _inner.Close();
        public override void Open() => _inner.Open();
        public override Task OpenAsync(CancellationToken cancellationToken) => _inner.OpenAsync(cancellationToken);

        protected override DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) =>
            new PostCommitAckDropTransaction(_inner.BeginTransaction(isolationLevel), this, _shouldDropAckAfterCommit);

        protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(System.Data.IsolationLevel isolationLevel, CancellationToken cancellationToken) =>
            new PostCommitAckDropTransaction(await _inner.BeginTransactionAsync(isolationLevel, cancellationToken), this, _shouldDropAckAfterCommit);

        protected override DbCommand CreateDbCommand() => new UnwrappingCommand(_inner.CreateCommand(), this);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync();
            await base.DisposeAsync();
        }
    }

    private sealed class PostCommitAckDropTransaction : DbTransaction
    {
        public readonly DbTransaction Inner;
        private readonly DbConnection _wrapperConn;
        private readonly Func<bool> _shouldDropAck;

        public PostCommitAckDropTransaction(DbTransaction inner, DbConnection wrapperConn, Func<bool> shouldDropAck)
        {
            Inner = inner;
            _wrapperConn = wrapperConn;
            _shouldDropAck = shouldDropAck;
        }

        protected override DbConnection DbConnection => _wrapperConn;
        public override System.Data.IsolationLevel IsolationLevel => Inner.IsolationLevel;

        public override void Commit()
        {
            Inner.Commit();
            if (_shouldDropAck())
            {
                throw new TimeoutException("Simulated TCP drop after server COMMIT succeeded.");
            }
        }

        public override async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            await Inner.CommitAsync(cancellationToken);
            if (_shouldDropAck())
            {
                throw new TimeoutException("Simulated TCP drop after server COMMIT succeeded.");
            }
        }

        public override void Rollback() => Inner.Rollback();
        public override Task RollbackAsync(CancellationToken cancellationToken = default) => Inner.RollbackAsync(cancellationToken);
        public override async ValueTask DisposeAsync()
        {
            await Inner.DisposeAsync();
            await base.DisposeAsync();
        }
    }

    private sealed class UnwrappingCommand : DbCommand
    {
        private readonly DbCommand _inner;
        private DbConnection? _wrapperConn;
        private DbTransaction? _wrapperTx;

        public UnwrappingCommand(DbCommand inner, DbConnection wrapperConn)
        {
            _inner = inner;
            _wrapperConn = wrapperConn;
        }

        [AllowNull]
        public override string CommandText { get => _inner.CommandText; set => _inner.CommandText = value!; }
        public override int CommandTimeout { get => _inner.CommandTimeout; set => _inner.CommandTimeout = value; }
        public override CommandType CommandType { get => _inner.CommandType; set => _inner.CommandType = value; }
        public override bool DesignTimeVisible { get => _inner.DesignTimeVisible; set => _inner.DesignTimeVisible = value; }
        public override UpdateRowSource UpdatedRowSource { get => _inner.UpdatedRowSource; set => _inner.UpdatedRowSource = value; }
        protected override DbConnection? DbConnection { get => _wrapperConn; set => _wrapperConn = value; }
        protected override DbParameterCollection DbParameterCollection => _inner.Parameters;

        protected override DbTransaction? DbTransaction
        {
            get => _wrapperTx;
            set
            {
                _wrapperTx = value;
                _inner.Transaction = (value as PostCommitAckDropTransaction)?.Inner ?? value;
            }
        }

        public override void Cancel() => _inner.Cancel();
        public override int ExecuteNonQuery() => _inner.ExecuteNonQuery();
        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken) => _inner.ExecuteNonQueryAsync(cancellationToken);
        public override object? ExecuteScalar() => _inner.ExecuteScalar();
        public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken) => _inner.ExecuteScalarAsync(cancellationToken);
        public override void Prepare() => _inner.Prepare();
        protected override DbParameter CreateDbParameter() => _inner.CreateParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => _inner.ExecuteReader(behavior);
        protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken) =>
            _inner.ExecuteReaderAsync(behavior, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync();
            await base.DisposeAsync();
        }
    }
}
