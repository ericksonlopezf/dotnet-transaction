// Copyright © Erickson Lopez. MIT License.
using System;
using EricksonLopez.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EricksonLopez.Transaction.Mediator;

/// <summary>
/// Provides extension methods for registering transaction pipeline behaviors into Microsoft Dependency Injection.
/// </summary>
public static class TransactionMediatorServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="TransactionPipelineBehavior{TRequest, TResponse}"/> as an open-generic pipeline behavior.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <returns>The <see cref="IServiceCollection"/> instance so that additional calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddTransactionPipelineBehavior(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPipelineBehavior<,>), typeof(TransactionPipelineBehavior<,>)));
        return services;
    }

    /// <summary>
    /// Registers the <see cref="TransactionPipelineBehavior{TRequest, TResponse}"/> with custom <see cref="TransactionPipelineOptions"/>.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <param name="configure">Configuration callback for <see cref="TransactionPipelineOptions"/>.</param>
    /// <returns>The <see cref="IServiceCollection"/> instance so that additional calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddTransactionPipelineBehavior(
        this IServiceCollection services,
        Action<TransactionPipelineOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new TransactionPipelineOptions();
        configure(options);

        services.TryAddSingleton(options);
        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPipelineBehavior<,>), typeof(TransactionPipelineBehavior<,>)));
        return services;
    }
}
