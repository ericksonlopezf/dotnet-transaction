// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Dapper;
using EricksonLopez.Transaction.Dapper;
using EricksonLopez.Transaction.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace EricksonLopez.Transaction.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class PostgreSqlMultiTenantRlsIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:15-alpine").Build();
    private string _appRoleConnectionString = string.Empty;

    private sealed class AmbientTenantAccessor
    {
        private static readonly AsyncLocal<string?> CurrentTenantHolder = new();

        public static string? CurrentTenant
        {
            get => CurrentTenantHolder.Value;
            set => CurrentTenantHolder.Value = value;
        }
    }

    private sealed class PostgreSqlRlsInterceptor : ITransactionLifecycleInterceptor
    {
        public async Task OnTransactionOpenedAsync(ITransactionContext context, CancellationToken cancellationToken = default)
        {
            string tenant = AmbientTenantAccessor.CurrentTenant ?? string.Empty;
            await context.ExecuteAsync(
                "SELECT set_config('app.current_tenant', @TenantId, true);",
                new { TenantId = tenant },
                cancellationToken: cancellationToken);
        }
    }

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var adminConn = new NpgsqlConnection(_container.GetConnectionString());
        await adminConn.OpenAsync();

        await using (NpgsqlCommand cmd = adminConn.CreateCommand())
        {
            cmd.CommandText = @"
                CREATE ROLE rls_tenant_user LOGIN PASSWORD 'rls_secret_pwd' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                CREATE TABLE tenant_invoices (
                    id SERIAL PRIMARY KEY,
                    tenant_id TEXT NOT NULL,
                    code TEXT NOT NULL
                );
                ALTER TABLE tenant_invoices ENABLE ROW LEVEL SECURITY;
                ALTER TABLE tenant_invoices FORCE ROW LEVEL SECURITY;

                CREATE POLICY tenant_isolation_policy ON tenant_invoices
                    USING (tenant_id = NULLIF(current_setting('app.current_tenant', true), ''))
                    WITH CHECK (tenant_id = NULLIF(current_setting('app.current_tenant', true), ''));

                GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_invoices TO rls_tenant_user;
                GRANT USAGE, SELECT ON SEQUENCE tenant_invoices_id_seq TO rls_tenant_user;";
            await cmd.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Username = "rls_tenant_user",
            Password = "rls_secret_pwd",
            MaxPoolSize = 8,
            MinPoolSize = 1,
            Pooling = true
        };
        _appRoleConnectionString = builder.ConnectionString;
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScenarioE_64ConcurrentRequestsAcross3TenantsSharingMaxPool8_WithExceptionsCancellationsAndMissingTenant_ShouldHaveZeroCrossTenantLeaks(
        bool deferAcquisitionByDefault)
    {
        await using (var cleanConn = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await cleanConn.OpenAsync();
            await using NpgsqlCommand truncate = cleanConn.CreateCommand();
            truncate.CommandText = "TRUNCATE TABLE tenant_invoices;";
            await truncate.ExecuteNonQueryAsync();
        }

        var services = new ServiceCollection();
        services.AddSingleton<ITransactionLifecycleInterceptor, PostgreSqlRlsInterceptor>();
        services.AddPostgreSqlTransaction(
            _appRoleConnectionString,
            opts => opts.DeferAcquisitionByDefault = deferAcquisitionByDefault);

        await using ServiceProvider provider = services.BuildServiceProvider();

        string[] tenants = ["Tenant-A", "Tenant-B", "Tenant-C"];
        var crossTenantViolations = new ConcurrentQueue<string>();
        int committedPerTenantA = 0;
        int committedPerTenantB = 0;
        int committedPerTenantC = 0;

        Task[] tasks = new Task[64];
        for (int i = 0; i < 64; i++)
        {
            int requestIndex = i;
            string assignedTenant = tenants[requestIndex % tenants.Length];

            tasks[i] = Task.Run(async () =>
            {
                AmbientTenantAccessor.CurrentTenant = assignedTenant;
                try
                {
                    await using AsyncServiceScope scope = provider.CreateAsyncScope();
                    var manager = scope.ServiceProvider.GetRequiredService<ITransactionManager>();

                    bool injectMidFlightException = requestIndex % 5 == 1; // ~20% throw exception mid-execution
                    bool injectCancellation = !injectMidFlightException && requestIndex % 10 == 3; // ~10% cancel

                    using var cts = new CancellationTokenSource();

                    try
                    {
                        await manager.ExecuteAsync(async ctx =>
                        {
                            await ctx.ExecuteAsync(
                                "INSERT INTO tenant_invoices (tenant_id, code) VALUES (@TenantId, @Code);",
                                new { TenantId = assignedTenant, Code = $"INV-{assignedTenant}-{requestIndex}" },
                                cancellationToken: cts.Token);

                            List<string> visibleTenants = (await ctx.QueryAsync<string>(
                                "SELECT DISTINCT tenant_id FROM tenant_invoices;",
                                cancellationToken: cts.Token)).ToList();

                            if (visibleTenants.Any(t => !string.Equals(t, assignedTenant, StringComparison.Ordinal)))
                            {
                                crossTenantViolations.Enqueue(
                                    $"Request {requestIndex} ({assignedTenant}) saw foreign rows: {string.Join(",", visibleTenants)}");
                            }

                            if (injectCancellation)
                            {
                                await cts.CancelAsync();
                                cts.Token.ThrowIfCancellationRequested();
                            }

                            if (injectMidFlightException)
                            {
                                throw new InvalidOperationException("Simulated mid-flight domain failure");
                            }
                        }, cancellationToken: cts.Token);

                        if (assignedTenant == "Tenant-A")
                        {
                            Interlocked.Increment(ref committedPerTenantA);
                        }
                        else if (assignedTenant == "Tenant-B")
                        {
                            Interlocked.Increment(ref committedPerTenantB);
                        }
                        else
                        {
                            Interlocked.Increment(ref committedPerTenantC);
                        }
                    }
                    catch (InvalidOperationException) when (injectMidFlightException)
                    {
                        // Expected rollback; verify connection returned to pool does NOT retain app.current_tenant!
                    }
                    catch (OperationCanceledException) when (injectCancellation)
                    {
                        // Expected cancellation rollback
                    }
                }
                finally
                {
                    AmbientTenantAccessor.CurrentTenant = null;
                }
            });
        }

        await Task.WhenAll(tasks);
        crossTenantViolations.Should().BeEmpty();

        // Fail-closed verification when tenant header is missing (even reusing warm pooled connections!)
        for (int probe = 0; probe < 8; probe++)
        {
            AmbientTenantAccessor.CurrentTenant = null;
            await using AsyncServiceScope scope = provider.CreateAsyncScope();
            var manager = scope.ServiceProvider.GetRequiredService<ITransactionManager>();

            await manager.ExecuteAsync(async ctx =>
            {
                long leakedRows = await ctx.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM tenant_invoices;");
                leakedRows.Should().Be(0L);

                PostgresException rlsViolation = await Assert.ThrowsAsync<PostgresException>(() =>
                    ctx.ExecuteAsync("INSERT INTO tenant_invoices (tenant_id, code) VALUES ('Tenant-A', 'FORGED');"));
                rlsViolation.SqlState.Should().Be("42501"); // insufficient_privilege (RLS WITH CHECK rejection)
            });
        }

        await using var verifyAdmin = new NpgsqlConnection(_container.GetConnectionString());
        await verifyAdmin.OpenAsync();
        await using NpgsqlCommand countCmd = verifyAdmin.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM tenant_invoices;";
        long persistedTotal = (long)(await countCmd.ExecuteScalarAsync())!;
        persistedTotal.Should().Be(committedPerTenantA + committedPerTenantB + committedPerTenantC);
    }

    [Fact]
    public async Task ScenarioC_LivePostgreSqlMvcc_DeferredKdfAndAutonomousFailedLoginAudit_ShouldSurviveOuterRollback()
    {
        await using (var adminConn = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await adminConn.OpenAsync();
            await using NpgsqlCommand ddl = adminConn.CreateCommand();
            ddl.CommandText = @"
                CREATE TABLE IF NOT EXISTS auth_users (id INT PRIMARY KEY, failed_attempts INT NOT NULL);
                CREATE TABLE IF NOT EXISTS auth_sessions (session_id TEXT PRIMARY KEY, user_id INT NOT NULL);
                CREATE TABLE IF NOT EXISTS auth_security_audit (id SERIAL PRIMARY KEY, user_id INT NOT NULL, code TEXT NOT NULL);
                TRUNCATE TABLE auth_users, auth_sessions, auth_security_audit;
                INSERT INTO auth_users (id, failed_attempts) VALUES (1, 0);";
            await ddl.ExecuteNonQueryAsync();
        }

        var services = new ServiceCollection();
        services.AddPostgreSqlTransaction(_container.GetConnectionString(), opts => opts.DeferAcquisitionByDefault = true);
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        var manager = scope.ServiceProvider.GetRequiredService<ITransactionManager>();
        var autonomous = scope.ServiceProvider.GetRequiredService<IAutonomousTransactionRunner>();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => manager.ExecuteAsync(async ctx =>
        {
            var deferred = (IDeferredTransactionContext)ctx;
            deferred.IsMaterialized.Should().BeFalse();

            // Simulated KDF before touching PostgreSQL pool
            await Task.Yield();
            deferred.IsMaterialized.Should().BeFalse();

            await ctx.ExecuteAsync("INSERT INTO auth_sessions (session_id, user_id) VALUES ('provisional', 1);");
            deferred.IsMaterialized.Should().BeTrue();

            await autonomous.ExecuteAsync(async (autoCtx, ct) =>
            {
                await autoCtx.ExecuteAsync("UPDATE auth_users SET failed_attempts = failed_attempts + 1 WHERE id = 1;", cancellationToken: ct);
                await autoCtx.ExecuteAsync("INSERT INTO auth_security_audit (user_id, code) VALUES (1, 'INVALID_PASSWORD');", cancellationToken: ct);
            });

            throw new UnauthorizedAccessException("Credentials rejected; outer session must roll back while lockout survives.");
        }));

        await using var checkConn = new NpgsqlConnection(_container.GetConnectionString());
        await checkConn.OpenAsync();
        (await checkConn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM auth_sessions;")).Should().Be(0L);
        (await checkConn.ExecuteScalarAsync<int>("SELECT failed_attempts FROM auth_users WHERE id = 1;")).Should().Be(1);
        (await checkConn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM auth_security_audit WHERE code = 'INVALID_PASSWORD';")).Should().Be(1L);
    }
}
