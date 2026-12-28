// Copyright © Erickson Lopez. MIT License.
using System;
using EricksonLopez.Transaction;
using EricksonLopez.Transaction.PostgreSql;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Provides extension methods for registering PostgreSQL transaction services into an <see cref="IServiceCollection"/>.
/// </summary>
public static class PostgreSqlTransactionExtensions
{
    /// <summary>
    /// Registers PostgreSQL database connection factory and transaction manager services using a connection string.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <param name="connectionString">The PostgreSQL database connection string.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="connectionString"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or consists only of white-space characters.</exception>
    public static IServiceCollection AddPostgreSqlTransaction(
        this IServiceCollection services,
        string connectionString) =>
        AddPostgreSqlTransaction(services, connectionString, configure: null);

    /// <summary>
    /// Registers PostgreSQL database connection factory and transaction manager services using a connection string
    /// and optional <see cref="PostgreSqlTransactionOptions"/> configuration.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <param name="connectionString">The PostgreSQL database connection string.</param>
    /// <param name="configure">Optional configuration callback for <see cref="PostgreSqlTransactionOptions"/>.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="connectionString"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or consists only of white-space characters.</exception>
    public static IServiceCollection AddPostgreSqlTransaction(
        this IServiceCollection services,
        string connectionString,
        Action<PostgreSqlTransactionOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var options = new PostgreSqlTransactionOptions();
        configure?.Invoke(options);

        services.TryAddSingleton(options);
        services.TryAddSingleton<NpgsqlDataSource>(_ => NpgsqlDataSource.Create(connectionString));
        services.TryAddScoped<IDbConnectionFactory>(static sp => new PostgreSqlConnectionFactory(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddScoped<PostgreSqlTransactionManager>();
        services.TryAddScoped<ITransactionManager>(sp => sp.GetRequiredService<PostgreSqlTransactionManager>());
        services.TryAddScoped<IAutonomousTransactionRunner, AutonomousTransactionRunner>();
        services.TryAddScoped<IDeferredTransactionUnitOfWork, DeferredTransactionUnitOfWork>();

        return services;
    }

    /// <summary>
    /// Registers PostgreSQL database connection factory and transaction manager services using an <see cref="NpgsqlDataSource"/>.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <param name="dataSource">The configured PostgreSQL data source.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="dataSource"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddPostgreSqlTransaction(
        this IServiceCollection services,
        NpgsqlDataSource dataSource) =>
        AddPostgreSqlTransaction(services, dataSource, configure: null);

    /// <summary>
    /// Registers PostgreSQL database connection factory and transaction manager services using an <see cref="NpgsqlDataSource"/>
    /// and optional <see cref="PostgreSqlTransactionOptions"/> configuration.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <param name="dataSource">The configured PostgreSQL data source.</param>
    /// <param name="configure">Optional configuration callback for <see cref="PostgreSqlTransactionOptions"/>.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="dataSource"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddPostgreSqlTransaction(
        this IServiceCollection services,
        NpgsqlDataSource dataSource,
        Action<PostgreSqlTransactionOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(dataSource);

        var options = new PostgreSqlTransactionOptions();
        configure?.Invoke(options);

        services.TryAddSingleton(options);
        services.TryAddSingleton(dataSource);
        services.TryAddScoped<IDbConnectionFactory>(static sp => new PostgreSqlConnectionFactory(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddScoped<PostgreSqlTransactionManager>();
        services.TryAddScoped<ITransactionManager>(sp => sp.GetRequiredService<PostgreSqlTransactionManager>());
        services.TryAddScoped<IAutonomousTransactionRunner, AutonomousTransactionRunner>();
        services.TryAddScoped<IDeferredTransactionUnitOfWork, DeferredTransactionUnitOfWork>();

        return services;
    }
}
