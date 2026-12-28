// Copyright © Erickson Lopez. MIT License.
using System;
using System.Text.Json.Serialization;

namespace EricksonLopez.Transaction.Showcase.Support;

public sealed record OrderPlacedEvent(string OrderId, string CustomerId, decimal Amount, DateTime TimestampUtc);

/// <summary>
/// AOT-compatible diagnostic snapshot of <see cref="TransactionOptions"/>.
/// </summary>
public sealed record TransactionOptionsSnapshot(
    string IsolationLevel,
    string NestedBehavior,
    bool ReadOnly,
    bool DeferAcquisition,
    bool OwnsConnection,
    bool CommitOnFailure,
    bool SanitizeTelemetryMetadata,
    double? TimeoutMs);

/// <summary>
/// Source-generated System.Text.Json context guaranteeing zero-reflection Native AOT serialization.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OrderPlacedEvent))]
[JsonSerializable(typeof(TransactionOptionsSnapshot))]
public sealed partial class ShowcaseJsonContext : JsonSerializerContext
{
}
