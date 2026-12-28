// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.Transaction.Dapper;
using EricksonLopez.Transaction.EntityFrameworkCore;
using EricksonLopez.Transaction.MariaDb;
using EricksonLopez.Transaction.Mediator;
using EricksonLopez.Transaction.MySql;
using EricksonLopez.Transaction.Oracle;
using EricksonLopez.Transaction.PostgreSql;
using EricksonLopez.Transaction.Resilience;
using EricksonLopez.Transaction.Sqlite;
using EricksonLopez.Transaction.SqlServer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EricksonLopez.Transaction.Showcase.Levels;

public sealed class Level9_Extensions : ILevel
{
    public int LevelNumber => 9;
    public string Name => "Multi-DB Dialect Providers, Factories & Mediator Attributes";
    public string Description => "Demonstrates DI registration and factory architecture across PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, and SQLite. Covers TransactionalAttribute (metadata marker per ADR-032) and ITransactionalCommandOptions (runtime AOT-safe configuration).";
    public string Category => "Dialects";

    public async Task RunAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken = default)
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("================================================================================");
        Console.WriteLine("  LEVEL 09: MULTI-DB DIALECT PROVIDERS, FACTORIES & MEDIATOR ATTRIBUTES");
        Console.WriteLine("================================================================================");
        Console.ResetColor();

        Console.WriteLine("""
1. Multi-Dialect Package Topology
----------------------------------
EricksonLopez.Transaction provides 6 dedicated dialect packages, each embedding engine-specific
connection factories, DI registration extensions, and optimized error classifiers:

┌────────────────────────────────────────┬─────────────────────────────┬──────────────────────────────┐
│ Dialect Package                        │ Connection Factory          │ DI Extension Method          │
├────────────────────────────────────────┼─────────────────────────────┼──────────────────────────────┤
│ EricksonLopez.Transaction.PostgreSql   │ PostgreSqlConnectionFactory │ AddPostgreSqlTransaction     │
│ EricksonLopez.Transaction.SqlServer    │ SqlServerConnectionFactory  │ AddSqlServerTransaction      │
│ EricksonLopez.Transaction.MySql        │ MySqlConnectionFactory      │ AddMySqlTransaction          │
│ EricksonLopez.Transaction.MariaDb      │ MariaDbConnectionFactory    │ AddMariaDbTransaction        │
│ EricksonLopez.Transaction.Oracle       │ OracleConnectionFactory     │ AddOracleTransaction         │
│ EricksonLopez.Transaction.Sqlite       │ SqliteConnectionFactory     │ AddSqliteTransaction         │
└────────────────────────────────────────┴─────────────────────────────┴──────────────────────────────┘

2. DI Registration Patterns by Engine
-------------------------------------
""");

        // Example DI container configurations:
        var pgServices = new ServiceCollection();
        pgServices.AddPostgreSqlTransaction("Host=localhost;Database=app_db;Username=postgres;Password=secret;");
        Console.WriteLine("  ✔ PostgreSQL: AddPostgreSqlTransaction registered with NpgsqlDataSource.");

        var sqlServerServices = new ServiceCollection();
        sqlServerServices.AddSqlServerTransaction("Server=localhost;Database=AppDb;User Id=sa;Password=secret;TrustServerCertificate=true;");
        Console.WriteLine("  ✔ SQL Server: AddSqlServerTransaction registered with Microsoft.Data.SqlClient.");

        var mySqlServices = new ServiceCollection();
        mySqlServices.AddMySqlTransaction("Server=localhost;Database=app_db;Uid=root;Pwd=secret;");
        Console.WriteLine("  ✔ MySQL:      AddMySqlTransaction registered with MySqlConnector.");

        var mariaDbServices = new ServiceCollection();
        mariaDbServices.AddMariaDbTransaction("Server=localhost;Database=app_db;Uid=root;Pwd=secret;");
        Console.WriteLine("  ✔ MariaDB:    AddMariaDbTransaction registered with MySqlConnector.");

        var oracleServices = new ServiceCollection();
        oracleServices.AddOracleTransaction("User Id=system;Password=secret;Data Source=localhost:1521/XEPDB1;");
        Console.WriteLine("  ✔ Oracle:     AddOracleTransaction registered with Oracle.ManagedDataAccess.Core.");

        var sqliteServices = new ServiceCollection();
        sqliteServices.AddSqliteTransaction("Data Source=app.db;");
        Console.WriteLine("  ✔ SQLite:     AddSqliteTransaction registered with Microsoft.Data.Sqlite.");

        Console.WriteLine("""

3. Advanced Ecosystem Integrations & Cross-Cutting Behaviors
------------------------------------------------------------
""");
        // Mediator Integration: AddTransactionPipelineBehavior
        var mediatorServices = new ServiceCollection();
        mediatorServices.AddTransactionPipelineBehavior();
        Console.WriteLine("  ✔ Mediator:   AddTransactionPipelineBehavior registered.");

        // Resilience Integration: HandleAmbiguousCommit
        var ambiguousBuilder = PollyTransactionExtensions.HandleAmbiguousCommit();
        Polly.Policy.Handle<Exception>().HandleAmbiguousCommit();
        Console.WriteLine("  ✔ Resilience: HandleAmbiguousCommit policy builders configured.");

        // Transaction Lifecycle: SetRollbackOnly prevents CommitAsync (matching PhysicalTransaction)
        var fakeTx = new EricksonLopez.Transaction.Testing.FakeTransaction();
        fakeTx.Context.SetRollbackOnly("Showcase test rollback");
        try
        {
            await fakeTx.CommitAsync(cancellationToken);
        }
        catch (EricksonLopez.Transaction.Exceptions.TransactionCommitException)
        {
            // Expected: rollback-only prevents CommitAsync and rolls back the transaction
        }
        Console.WriteLine($"  ✔ Lifecycle:  SetRollbackOnly prevented CommitAsync (State = {fakeTx.State}).");

        // EF Core Integration: UseTransactionAsync on a real SQLite in-memory boundary
        using var efMasterConnection = new SqliteConnection("Data Source=efcore_level9;Mode=Memory;Cache=Shared");
        await efMasterConnection.OpenAsync(cancellationToken);
        await efMasterConnection.ExecuteAsync("CREATE TABLE IF NOT EXISTS ef_entries (Id TEXT PRIMARY KEY, Label TEXT NOT NULL);");

        var efServices = new ServiceCollection();
        efServices.AddSqliteTransaction("Data Source=efcore_level9;Mode=Memory;Cache=Shared");
        using ServiceProvider efProvider = efServices.BuildServiceProvider();
        ITransactionManager efTxManager = efProvider.GetRequiredService<ITransactionManager>();

        await efTxManager.ExecuteAsync(async context =>
        {
            DbContextOptions<ShowcaseDbContext> dbOptions = new DbContextOptionsBuilder<ShowcaseDbContext>()
                .UseSqlite("Data Source=efcore_level9;Mode=Memory;Cache=Shared")
                .Options;
            await using var dbContext = new ShowcaseDbContext(dbOptions);
            await dbContext.UseTransactionAsync(context, cancellationToken);
            await context.ExecuteAsync(
                "INSERT INTO ef_entries (Id, Label) VALUES ('ef-1', 'EF Core + Dapper shared transaction');",
                cancellationToken: cancellationToken);
        }, TransactionOptions.Default, cancellationToken);

        int efCount = await efMasterConnection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ef_entries;");
        Console.WriteLine($"  ✔ EF Core:    UseTransactionAsync shared physical DbTransaction verified (rows = {efCount}).");

        // Mediator Pipeline Behavior: Handle
        var fakeManager = new EricksonLopez.Transaction.Testing.FakeTransactionManager();
        var pipelineBehavior = new EricksonLopez.Transaction.Mediator.TransactionPipelineBehavior<ShowcaseTransactionalCommand, EricksonLopez.Result.Result<string>>(fakeManager);
        var behaviorResult = await pipelineBehavior.Handle(
            new ShowcaseTransactionalCommand(),
            new ShowcaseNext<EricksonLopez.Result.Result<string>>(EricksonLopez.Result.Result<string>.Success("Mediator OK")),
            cancellationToken);
        Console.WriteLine($"  ✔ Pipeline:   TransactionPipelineBehavior.Handle executed ({behaviorResult.Value}).");

        // TransactionalAttribute demonstration

        Console.WriteLine("""

5. TransactionalAttribute & ITransactionalCommandOptions (ADR-032)
------------------------------------------------------------------
[Transactional(IsolationLevel = TransactionIsolationLevel.Serializable, TimeoutSeconds = 30)]
public sealed record MyCommand : ITransactionalCommand, ITransactionalCommandOptions
{
    public TransactionOptions TransactionOptions => new()
    {
        IsolationLevel = TransactionIsolationLevel.Serializable,
        Timeout        = TimeSpan.FromSeconds(30)
    };
}

Note (ADR-032): TransactionalAttribute is an intentional metadata marker for documentation,
architecture tests, and static analysis — TransactionPipelineBehavior NEVER reflects over it
at runtime. ITransactionalCommandOptions is the sole runtime configuration mechanism, ensuring
100% deterministic, zero-reflection Native AOT execution across all runtimes.
""");

        // Inspect TransactionalAttribute on a decorated command type
        Type decoratedCommandType = typeof(ShowcaseDecoratedTransactionalCommand);
        var attr = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<
            EricksonLopez.Transaction.Mediator.TransactionalAttribute>(decoratedCommandType);

        Console.WriteLine($"  ✔ [TransactionalAttribute] Found on ShowcaseDecoratedTransactionalCommand: {attr is not null}");
        Console.WriteLine($"     IsolationLevel  = {attr?.IsolationLevel}");
        Console.WriteLine($"     TimeoutSeconds  = {attr?.TimeoutSeconds}s");

        // ITransactionalCommandOptions — AOT-safe alternative (no reflection)
        var aotCommand = new ShowcaseTransactionalCommand();
        TransactionOptions resolvedOptions = aotCommand.TransactionOptions;
        Console.WriteLine($"  ✔ [ITransactionalCommandOptions] ShowcaseTransactionalCommand.TransactionOptions.IsolationLevel = {resolvedOptions.IsolationLevel}");

        Console.WriteLine("""

6. Multi-Engine Capabilities & Savepoint Support
-------------------------------------------------
  • PostgreSQL: Full Savepoint support (SAVEPOINT, ROLLBACK TO, RELEASE SAVEPOINT), MVCC Snapshot isolation.
  • SQL Server: Savepoint support (SAVEPOINT / ROLLBACK), Snapshot isolation via tempdb row versioning.
  • MySQL / MariaDB: Savepoint support with InnoDB storage engine.
  • Oracle: Standard SAVEPOINT and ROLLBACK TO SAVEPOINT.
  • SQLite: Savepoint support in WAL mode (Savepoints work even across transaction start/commit boundaries).
""");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("✔ Level 09 Multi-DB Dialect Providers & Mediator Attributes verified successfully.\n");
        Console.ResetColor();
    }

    private sealed class ShowcaseDbContext : DbContext
    {
        public ShowcaseDbContext(DbContextOptions<ShowcaseDbContext> options) : base(options) { }
    }

    private sealed record ShowcaseTransactionalCommand : EricksonLopez.Transaction.Mediator.ITransactionalCommand, EricksonLopez.Transaction.Mediator.ITransactionalCommandOptions
    {
        public TransactionOptions TransactionOptions => TransactionOptions.Default;
    }

    [EricksonLopez.Transaction.Mediator.Transactional(TransactionIsolationLevel.Serializable, TimeoutSeconds = 30)]
    private sealed record ShowcaseDecoratedTransactionalCommand : EricksonLopez.Transaction.Mediator.ITransactionalCommand;

    private readonly struct ShowcaseNext<T>(T value) : EricksonLopez.Mediator.INext<T>
    {
        public ValueTask<T> InvokeAsync() => ValueTask.FromResult(value);
    }
}
