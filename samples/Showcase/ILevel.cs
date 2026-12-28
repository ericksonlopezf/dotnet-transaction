// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.Transaction.Showcase;

public interface ILevel
{
    int LevelNumber { get; }

    string Name { get; }

    string Description { get; }

    string Category { get; }

    Task RunAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken = default);
}
