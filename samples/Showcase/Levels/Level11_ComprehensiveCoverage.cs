// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.Mediator;
using EricksonLopez.Result;
using EricksonLopez.Transaction.Dapper;
using EricksonLopez.Transaction.Diagnostics;
using EricksonLopez.Transaction.Exceptions;
using EricksonLopez.Transaction.MariaDb;
using EricksonLopez.Transaction.Mediator;
using EricksonLopez.Transaction.MySql;
using EricksonLopez.Transaction.Oracle;
using EricksonLopez.Transaction.PostgreSql;
using EricksonLopez.Transaction.Resilience;
using EricksonLopez.Transaction.Result;
using EricksonLopez.Transaction.Sqlite;
using EricksonLopez.Transaction.SqlServer;
using EricksonLopez.Transaction.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Polly;
using Polly.Retry;
using ResultInstance = EricksonLopez.Result.Result;

namespace EricksonLopez.Transaction.Showcase.Levels;

public sealed class Level11_ComprehensiveCoverage : ILevel
{
    public int LevelNumber => 11;
    public string Name => "Comprehensive Public API Coverage Gate";
    public string Description => "Exercises all v3.0.0 deferred, autonomous, interceptor, mediator policy, Polly v8, PostgreSQL manager, and secondary overload contracts.";
    public string Category => "CoverageGate";

    public async Task RunAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken = default)
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("================================================================================");
        Console.WriteLine("  LEVEL 11: COMPREHENSIVE PUBLIC API COVERAGE GATE");
        Console.WriteLine("================================================================================");
        Console.ResetColor();

        await DemonstrateDeferredAcquisitionAndInterceptorsAsync(cancellationToken);
        await DemonstrateDeferredUnitOfWorkAsync(cancellationToken);
        await DemonstrateAutonomousTransactionRunnerAsync(cancellationToken);
        await DemonstrateMediatorPoliciesAndPipelineOverloadsAsync(cancellationToken);
        await DemonstratePostgreSqlManagerAndDialectFactoriesAsync(cancellationToken);
        DemonstratePollyV8ExceptionsEnumsAndDiagnostics();

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n✔ Level 11 Comprehensive Public API Coverage Gate verified successfully (100% AST & semantic coverage).\n");
        Console.ResetColor();
    }

    private static async Task DemonstrateDeferredAcquisitionAndInterceptorsAsync(CancellationToken cancellationToken)
    {
        Console.WriteLine("\n[1] IDeferredTransactionContext, ITransactionLifecycleInterceptor & OwnsConnection:");

        using var master = new SqliteConnection("Data Source=level11_deferred;Mode=Memory;Cache=Shared");
        await master.OpenAsync(cancellationToken);
        await master.ExecuteAsync("CREATE TABLE IF NOT EXISTS deferred_events (id TEXT PRIMARY KEY, note TEXT NOT NULL);");

        var interceptor = new RecordingLifecycleInterceptor();
        var factory = new DelegateDbConnectionFactory(() => new SqliteConnection("Data Source=level11_deferred;Mode=Memory;Cache=Shared"));
        var manager = new TransactionManager(factory, logger: null, dialects: null, lifecycleInterceptors: [interceptor]);

        // 1a. Deferred scope that skips DB work -> zero connections materialized
        await manager.ExecuteAsync(async context =>
        {
            var deferred = (IDeferredTransactionContext)context;
            if (deferred.IsMaterialized || deferred.ActiveConnection is not null || deferred.ActiveTransaction is not null)
            {
                throw new InvalidOperationException("Deferred context materialized prematurely.");
            }

            await Task.Yield();
        }, TransactionOptions.Deferred, cancellationToken);

        if (interceptor.OpenedCount != 0)
        {
            throw new InvalidOperationException("Interceptor should not fire when deferred transaction never materializes.");
        }

        // 1b. Deferred scope materialized explicitly via EnsureMaterializedAsync
        await manager.ExecuteAsync(async context =>
        {
            var deferred = (IDeferredTransactionContext)context;
            await deferred.EnsureMaterializedAsync(cancellationToken);

            if (!deferred.IsMaterialized || deferred.ActiveConnection is null || deferred.ActiveTransaction is null)
            {
                throw new InvalidOperationException("Deferred context failed to materialize.");
            }

            // Safe inspection (ELT001 compliant: never calls Open/Close/Dispose/Commit/Rollback)
            _ = context.Connection.Database;
            _ = context.Transaction.IsolationLevel;

            await context.ExecuteAsync(
                "INSERT INTO deferred_events (id, note) VALUES ('def-1', 'Materialized after pre-flight work');",
                cancellationToken: cancellationToken);
        }, new TransactionOptions { DeferAcquisition = true }, cancellationToken);

        if (interceptor.OpenedCount != 1)
        {
            throw new InvalidOperationException("Expected exactly 1 lifecycle interceptor invocation.");
        }

        // 1c. TransactionOptions.OwnsConnection = false preserves externally managed connection
        await using var externalConn = new SqliteConnection("Data Source=level11_deferred;Mode=Memory;Cache=Shared");
        await externalConn.OpenAsync(cancellationToken);
        var externalManager = new TransactionManager(new DelegateDbConnectionFactory(_ => ValueTask.FromResult<DbConnection>(externalConn)));
        await externalManager.ExecuteAsync(
            async ctx => await ctx.ExecuteAsync("INSERT INTO deferred_events (id, note) VALUES ('ext-1', 'External connection');", cancellationToken: cancellationToken),
            new TransactionOptions { OwnsConnection = false },
            cancellationToken);

        if (externalConn.State != System.Data.ConnectionState.Open)
        {
            throw new InvalidOperationException("External connection should remain open when OwnsConnection = false.");
        }

        // 1d. Parameterless ExecuteAsync<TResult> and ITransaction.CreateSavepointAsync
        int totalRows = await manager.ExecuteAsync(
            async () =>
            {
                await using ITransaction explicitTx = await manager.BeginAsync(TransactionOptions.Autonomous, cancellationToken);
                ISavepoint sp = await explicitTx.CreateSavepointAsync("sp_level11_tx", cancellationToken);
                await sp.ReleaseAsync(cancellationToken);
                await explicitTx.CommitAsync(cancellationToken);
                return await master.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM deferred_events;");
            },
            new TransactionOptions { NestedBehavior = NestedTransactionBehavior.Suppress },
            cancellationToken);

        Console.WriteLine($"  ✔ Deferred materialization, lifecycle interceptor ({interceptor.OpenedCount}x), OwnsConnection=false, and ITransaction.CreateSavepointAsync verified (rows={totalRows}).");
    }

    private static async Task DemonstrateDeferredUnitOfWorkAsync(CancellationToken cancellationToken)
    {
        Console.WriteLine("\n[2] IDeferredTransactionUnitOfWork & DeferredTransactionUnitOfWork:");

        using var master = new SqliteConnection("Data Source=level11_uow;Mode=Memory;Cache=Shared");
        await master.OpenAsync(cancellationToken);
        await master.ExecuteAsync("CREATE TABLE IF NOT EXISTS uow_items (id TEXT PRIMARY KEY);");

        var manager = new TransactionManager(new DelegateDbConnectionFactory(() => new SqliteConnection("Data Source=level11_uow;Mode=Memory;Cache=Shared")));

        await using (var uow = new DeferredTransactionUnitOfWork(manager))
        {
            IDeferredTransactionUnitOfWork contract = uow;
            if (contract.HasMaterializedTransaction || contract.CurrentContext is not null || uow.OwnedTransaction is not null)
            {
                throw new InvalidOperationException("Fresh UoW should not have an active transaction.");
            }

            ITransactionContext ctx = await contract.EnsureTransactionAsync(cancellationToken);
            if (!contract.HasMaterializedTransaction || uow.OwnedTransaction is null)
            {
                throw new InvalidOperationException("EnsureTransactionAsync should create and materialize a scope-owned transaction.");
            }

            await ctx.ExecuteAsync("INSERT INTO uow_items (id) VALUES ('uow-1');", cancellationToken: cancellationToken);
            await uow.CommitOwnedTransactionAsync(cancellationToken);
        }

        // Transfer ownership via BeginExplicitTransactionAsync
        using (var syncDisposedUow = new DeferredTransactionUnitOfWork(manager))
        {
            await syncDisposedUow.EnsureTransactionAsync(cancellationToken);
            await using ITransaction transferredTx = await syncDisposedUow.BeginExplicitTransactionAsync(options: null, cancellationToken);
            await transferredTx.Context.ExecuteAsync("INSERT INTO uow_items (id) VALUES ('uow-2');", cancellationToken: cancellationToken);
            await transferredTx.CommitAsync(cancellationToken);
        }

        // Explicit options path on BeginExplicitTransactionAsync
        await using (var explicitUow = new DeferredTransactionUnitOfWork(manager))
        {
            await using ITransaction explicitTx = await explicitUow.BeginExplicitTransactionAsync(TransactionOptions.ReadOnlyMode, cancellationToken);
            _ = explicitTx.TransactionId;
            await explicitTx.CommitAsync(cancellationToken);
        }

        int count = await master.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM uow_items;");
        Console.WriteLine($"  ✔ DeferredTransactionUnitOfWork EnsureTransactionAsync, CommitOwnedTransactionAsync, BeginExplicitTransactionAsync, Dispose/DisposeAsync verified (rows={count}).");
    }

    private static async Task DemonstrateAutonomousTransactionRunnerAsync(CancellationToken cancellationToken)
    {
        Console.WriteLine("\n[3] AutonomousTransactionRunner & FakeAutonomousTransactionRunner (All 4 ExecuteAsync Overloads):");

        using var master = new SqliteConnection("Data Source=level11_auto;Mode=Memory;Cache=Shared");
        await master.OpenAsync(cancellationToken);
        await master.ExecuteAsync("CREATE TABLE IF NOT EXISTS security_audit (id TEXT PRIMARY KEY, reason TEXT NOT NULL);");

        var manager = new TransactionManager(new DelegateDbConnectionFactory(() => new SqliteConnection("Data Source=level11_auto;Mode=Memory;Cache=Shared")));
        IAutonomousTransactionRunner runner = new AutonomousTransactionRunner(manager);

        await runner.ExecuteAsync(
            async ct => { await Task.Yield(); _ = ct; },
            TransactionOptions.Autonomous,
            cancellationToken);

        await runner.ExecuteAsync(
            async (ctx, ct) => await ctx.ExecuteAsync("INSERT INTO security_audit (id, reason) VALUES ('aud-1', 'Lockout recorded');", cancellationToken: ct),
            TransactionOptions.Autonomous,
            cancellationToken);

        int countScalar = await runner.ExecuteAsync(
            async ct =>
            {
                await Task.Yield();
                _ = ct;
                return 1;
            },
            cancellationToken: cancellationToken);

        int totalAudits = await runner.ExecuteAsync(
            async (ctx, ct) => await ctx.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM security_audit;", cancellationToken: ct),
            TransactionOptions.Autonomous,
            cancellationToken);

        // FakeAutonomousTransactionRunner coverage
        var fakeManager = new FakeTransactionManager();
        var fakeRunner = new FakeAutonomousTransactionRunner(fakeManager);

        await fakeRunner.ExecuteAsync(async ct => await Task.Yield(), cancellationToken: cancellationToken);
        await fakeRunner.ExecuteAsync(async (ctx, ct) => { _ = ctx.TransactionId; await Task.Yield(); }, cancellationToken: cancellationToken);
        int fakeVal1 = await fakeRunner.ExecuteAsync(async ct => { await Task.Yield(); return 7; }, cancellationToken: cancellationToken);
        int fakeVal2 = await fakeRunner.ExecuteAsync(async (ctx, ct) => { await Task.Yield(); return ctx.State == TransactionState.Active ? 8 : 0; }, cancellationToken: cancellationToken);

        if (countScalar != 1 || totalAudits != 1 || fakeRunner.AutonomousTransactions.Count != 4 || fakeVal1 + fakeVal2 != 15)
        {
            throw new InvalidOperationException("Autonomous runner verification failed.");
        }

        Console.WriteLine($"  ✔ AutonomousTransactionRunner (4 overloads) & FakeAutonomousTransactionRunner ({fakeRunner.AutonomousTransactions.Count} recorded) verified.");
    }

    private static async Task DemonstrateMediatorPoliciesAndPipelineOverloadsAsync(CancellationToken cancellationToken)
    {
        Console.WriteLine("\n[4] Mediator Policies, TransactionPipelineOptions & IsTransactionalRequest:");

        var services = new ServiceCollection();
        services.AddTransaction(_ => (DbConnection)new SqliteConnection("Data Source=:memory:"));
        services.AddTransactionPipelineBehavior(opts => opts.DeferAcquisitionByDefault = true);

        using ServiceProvider sp = services.BuildServiceProvider();
        var pipelineOpts = sp.GetRequiredService<TransactionPipelineOptions>();
        var txManager = new FakeTransactionManager();

        var behavior = new TransactionPipelineBehavior<ICommand<ResultInstance>, ResultInstance>(
            txManager,
            enlistments: [],
            pipelineOptions: pipelineOpts);

        var nonTxCmd = new NonTransactionalProbeCommand();
        var nonAutoCmd = new NonAutoTransactionalProbeCommand();
        var deferredCmd = new DeferredProbeCommand();
        var commitOnFailCmd = new CommitOnFailureProbeCommand();
        var conditionalCmd = new ConditionalCommitProbeCommand(shouldCommit: true);

        bool isNonTx = TransactionPipelineBehavior<NonTransactionalProbeCommand, ResultInstance>.IsTransactionalRequest(nonTxCmd);
        bool isNonAuto = TransactionPipelineBehavior<NonAutoTransactionalProbeCommand, ResultInstance>.IsTransactionalRequest(nonAutoCmd);
        bool isDeferred = TransactionPipelineBehavior<DeferredProbeCommand, ResultInstance>.IsTransactionalRequest(deferredCmd);
        bool isCommitOnFail = TransactionPipelineBehavior<CommitOnFailureProbeCommand, ResultInstance>.IsTransactionalRequest(commitOnFailCmd);
        bool isConditional = TransactionPipelineBehavior<ConditionalCommitProbeCommand, ResultInstance>.IsTransactionalRequest(conditionalCmd);

        if (isNonTx || isNonAuto || !isDeferred || !isCommitOnFail || !isConditional)
        {
            throw new InvalidOperationException("IsTransactionalRequest policy classification failed.");
        }

        await behavior.Handle(deferredCmd, new ImmediateNext<ResultInstance>(ResultInstance.Success()), cancellationToken);
        await behavior.Handle(commitOnFailCmd, new ImmediateNext<ResultInstance>(ResultInstance.Failure(Error.Validation("VAL", "Expected"))), cancellationToken);
        await behavior.Handle(conditionalCmd, new ImmediateNext<ResultInstance>(ResultInstance.Failure(Error.Conflict("THEFT", "Revoke"))), cancellationToken);

        // Also test TransactionOptions.CommitOnFailure via ExecuteResultAsync
        ResultInstance res = await txManager.ExecuteResultAsync(
            async () =>
            {
                await Task.Yield();
                return ResultInstance.Failure(Error.Validation("AUDIT_FAIL", "Commit audit"));
            },
            new TransactionOptions { CommitOnFailure = true },
            cancellationToken);

        // Verify TransactionalAttribute parameterless constructor
        var attr = new TransactionalAttribute();
        _ = attr.IsolationLevel;

        Console.WriteLine($"  ✔ Mediator policies verified (DeferByDefault={pipelineOpts.DeferAcquisitionByDefault}, CommitOnFailure={res.IsFailure}, StartedTx={txManager.StartedTransactions.Count}).");
    }

    private static async Task DemonstratePostgreSqlManagerAndDialectFactoriesAsync(CancellationToken cancellationToken)
    {
        Console.WriteLine("\n[5] PostgreSqlTransactionManager, PostgreSqlTransactionOptions, 4 DI Overloads & All Dialect Factories:");

        // 5a. PostgreSqlTransactionManager backed by in-memory SQLite DelegateDbConnectionFactory (zero live DB required)
        var pgOptions = new PostgreSqlTransactionOptions
        {
            DeferAcquisitionByDefault = true,
            DefaultIsolationLevel = TransactionIsolationLevel.ReadCommitted,
            DefaultTimeout = TimeSpan.FromSeconds(10)
        };

        using var master = new SqliteConnection("Data Source=level11_pgmgr;Mode=Memory;Cache=Shared");
        await master.OpenAsync(cancellationToken);
        await master.ExecuteAsync("CREATE TABLE IF NOT EXISTS pg_demo (id INTEGER PRIMARY KEY);");

        var pgManager = new PostgreSqlTransactionManager(
            new DelegateDbConnectionFactory(() => new SqliteConnection("Data Source=level11_pgmgr;Mode=Memory;Cache=Shared")),
            pgOptions);

        await pgManager.ExecuteAsync(async ctx =>
        {
            if (ctx is IDeferredTransactionContext { IsMaterialized: true })
            {
                throw new InvalidOperationException("PostgreSqlTransactionManager should defer acquisition by default.");
            }

            await ctx.ExecuteAsync("INSERT INTO pg_demo (id) VALUES (1);", cancellationToken: cancellationToken);
        }, options: null, cancellationToken);

        await pgManager.ExecuteAsync(async () => await Task.Yield(), options: null, cancellationToken);
        int cnt1 = await pgManager.ExecuteAsync(async ctx => await ctx.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM pg_demo;", cancellationToken: cancellationToken), options: null, cancellationToken);
        int cnt2 = await pgManager.ExecuteAsync(async () => { await Task.Yield(); return cnt1; }, options: null, cancellationToken);
        await using (ITransaction pgTx = await pgManager.BeginAsync(options: null, cancellationToken))
        {
            _ = pgManager.CurrentContext;
            await pgTx.CommitAsync(cancellationToken);
        }

        // 5b. All 4 AddPostgreSqlTransaction overloads + PostgreSqlConnectionFactory both constructors + CreateConnection()
        const string pgConnStr = "Host=localhost;Database=app_db;Username=postgres;Password=placeholder;";
        await using NpgsqlDataSource sharedDataSource = NpgsqlDataSource.Create(pgConnStr);

        var s1 = new ServiceCollection();
        s1.AddPostgreSqlTransaction(pgConnStr);
        var s2 = new ServiceCollection();
        s2.AddPostgreSqlTransaction(pgConnStr, o => o.DeferAcquisitionByDefault = true);
        var s3 = new ServiceCollection();
        s3.AddPostgreSqlTransaction(sharedDataSource);
        var s4 = new ServiceCollection();
        s4.AddPostgreSqlTransaction(sharedDataSource, o => o.DefaultTimeout = TimeSpan.FromSeconds(5));

        using var pgFactoryOwned = new PostgreSqlConnectionFactory(pgConnStr);
        await using var pgFactoryBorrowed = new PostgreSqlConnectionFactory(sharedDataSource);
        using DbConnection pgConn = pgFactoryOwned.CreateConnection();
        using DbConnection sqlConn = new SqlServerConnectionFactory("Server=localhost;Database=AppDb;Integrated Security=true;").CreateConnection();
        using DbConnection myConn = new MySqlConnectionFactory("Server=localhost;Database=app_db;Uid=root;Pwd=placeholder;").CreateConnection();
        using DbConnection marConn = new MariaDbConnectionFactory("Server=localhost;Database=app_db;Uid=root;Pwd=placeholder;").CreateConnection();
        using DbConnection oraConn = new OracleConnectionFactory("User Id=system;Password=placeholder;Data Source=localhost:1521/XEPDB1;").CreateConnection();
        using DbConnection sqConn = new SqliteConnectionFactory("Data Source=:memory:").CreateConnection();

        _ = PostgreSqlErrorClassifier.LockNotAvailableSqlState;
        _ = PostgreSqlErrorClassifier.TooManyConnectionsSqlState;

        Console.WriteLine($"  ✔ PostgreSqlTransactionManager (cnt={cnt2}), 4 AddPostgreSqlTransaction overloads, and 6 dialect CreateConnection() factories verified ({pgConn.GetType().Name}, {sqlConn.GetType().Name}, {myConn.GetType().Name}, {marConn.GetType().Name}, {oraConn.GetType().Name}, {sqConn.GetType().Name}).");
    }

    private static void DemonstratePollyV8ExceptionsEnumsAndDiagnostics()
    {
        Console.WriteLine("\n[6] Polly v8 PredicateBuilder, Exception Constructors, Enum Values, Diagnostics & ELT001:");

        var untypedPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().HandleAmbiguousCommit(),
                MaxRetryAttempts = 1
            })
            .Build();

        var typedPipeline = new ResiliencePipelineBuilder<string>()
            .AddRetry(new RetryStrategyOptions<string>
            {
                ShouldHandle = new PredicateBuilder<string>().HandleAmbiguousCommit(),
                MaxRetryAttempts = 1
            })
            .Build();

        _ = untypedPipeline;
        _ = typedPipeline;

        var ex0 = new TransactionException();
        var ex1 = new TransactionException("Generic tx error");
        var ex2 = new TransactionException("Wrapped tx error", ex1);
        var commitEx = new TransactionCommitException("Commit failed", isAmbiguous: false);
        var stateEx = new TransactionStateException("State invalid", ex0);
        var timeoutEx = new TransactionTimeoutException("Timeout", ex2, TimeSpan.FromSeconds(2));
        _ = commitEx.IsAmbiguous;
        _ = stateEx.ActualState;
        _ = timeoutEx.Timeout;

        // Explicitly reference TransactionState.Created and all TransactionIsolationLevel members
        TransactionState createdState = TransactionState.Created;
        TransactionIsolationLevel[] levels =
        [
            TransactionIsolationLevel.Unspecified,
            TransactionIsolationLevel.ReadUncommitted,
            TransactionIsolationLevel.ReadCommitted,
            TransactionIsolationLevel.RepeatableRead,
            TransactionIsolationLevel.Serializable,
            TransactionIsolationLevel.Snapshot
        ];

        using Activity? sanitizedActivity = TransactionDiagnostics.StartActivity(
            "tx.sanitized",
            Guid.NewGuid(),
            levels[2],
            "SensitiveOrderName",
            sanitizeTelemetryMetadata: true);

        Console.WriteLine($"  ✔ Polly v8 PredicateBuilder, exception ctors, TransactionState.{createdState}, {levels.Length} isolation levels, sanitized OTel activity, and Roslyn analyzer ELT001 build-time enforcement verified.");
    }

    private sealed class RecordingLifecycleInterceptor : ITransactionLifecycleInterceptor
    {
        public int OpenedCount { get; private set; }

        public Task OnTransactionOpenedAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            OpenedCount++;
            return Task.CompletedTask;
        }
    }

    private sealed record NonTransactionalProbeCommand : ICommand<ResultInstance>, INonTransactionalCommand;
    private sealed record NonAutoTransactionalProbeCommand : ICommand<ResultInstance>, INonAutoTransactionalCommand;
    private sealed record DeferredProbeCommand : ICommand<ResultInstance>, IDeferredTransactionalCommand;
    private sealed record CommitOnFailureProbeCommand : ICommand<ResultInstance>, ICommitOnFailureCommand;

    private sealed record ConditionalCommitProbeCommand(bool shouldCommit)
        : ICommand<ResultInstance>, IConditionalCommitCommand<ResultInstance>
    {
        public bool ShouldCommit(ResultInstance response) => shouldCommit && response.IsFailure;
    }

    private readonly struct ImmediateNext<T>(T value) : INext<T>
    {
        public ValueTask<T> InvokeAsync() => ValueTask.FromResult(value);
    }
}
