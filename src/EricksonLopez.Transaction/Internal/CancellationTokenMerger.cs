// Copyright © Erickson Lopez. MIT License.
using System.Threading;

namespace EricksonLopez.Transaction.Internal;

/// <summary>
/// Merges ambient and per-operation cancellation tokens without allocating a linked <see cref="CancellationTokenSource"/>
/// when at least one token cannot be canceled or both tokens are identical.
/// </summary>
internal static class CancellationTokenMerger
{
    public static (CancellationToken Token, CancellationTokenSource? LinkedCts) Merge(
        CancellationToken primary,
        CancellationToken secondary)
    {
        if (!secondary.CanBeCanceled || secondary == primary)
        {
            return (primary, null);
        }

        if (!primary.CanBeCanceled)
        {
            return (secondary, null);
        }

        CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(primary, secondary);
        return (linkedCts.Token, linkedCts);
    }
}
