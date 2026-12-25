// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.EdgeCases;
using Ignixa.Serialization.SourceNodes;

namespace Ignixa.FhirFakes.DataQuality;

/// <summary>
/// Injects realistic data-quality faults into an already-generated resource, opt-in and seeded: for each rated fault it
/// decides per resource, with <see cref="FaultDecisions"/>, whether the resource carries it, and if so applies it to one
/// applicable element and records it in a <see cref="MutationManifest"/>.
/// </summary>
/// <remarks>
/// <para>
/// Supports the faults that make sense on one resource tree (<see cref="SupportedFaults"/>). The graph-level faults
/// (<see cref="FaultKind.DroppedOptionalLink"/>, <see cref="FaultKind.ExactDuplicate"/>,
/// <see cref="FaultKind.DuplicateIdentifier"/>) and those needing clinical knowledge
/// (<see cref="FaultKind.ImplausibleValue"/>, <see cref="FaultKind.BoilerplateNarrative"/>) are applied by the cohort
/// engine (<c>Ignixa.FhirFakes.Cohort</c>) and rejected here.
/// </para>
/// <para>
/// Validity: a fault never makes a resource that is valid against the base specification invalid.
/// <see cref="FaultKind.FreeTextCode"/> and <see cref="FaultKind.CodeSystemFallback"/> skip elements with a required
/// binding; <see cref="FaultKind.MissingUnit"/> skips the quantity types that need a unit (Age, Count, Distance,
/// Duration and MoneyQuantity) and <see cref="FaultKind.FloatNoise"/> a Count, which is a whole number; and faults on units, numbers and
/// date precision skip the bounds of a Range and of a Period with both bounds, which are compared with each other. Profile
/// rules are not consulted.
/// </para>
/// <para>
/// Determinism: a decision depends only on the seed, the resource's type and id, the fault and its effective rate, so
/// rating another fault never changes which resources a fault is decided for. The element a decided fault lands on is
/// chosen, with <see cref="FaultDecisions.Choose"/>, among its candidates in the resource as given, in schema-typed
/// depth-first order; <c>meta</c>, of the resource or of any contained one, is never a candidate. Faults apply in
/// ascending <see cref="FaultKind"/> order. A fault decided for a resource applies only when the resource has an
/// eligible target that does not overlap an earlier change: with no candidate, or when its element is, contains or lies
/// within one an earlier fault changed (as a unit cannot be both missing and misspelled), it is skipped and not
/// recorded. Every change is prepared before the first is written, so a chosen element that cannot take its fault fails
/// the call before anything changes.
/// </para>
/// <para>
/// Thread safety: the pipeline is immutable, so <see cref="Apply"/> may run concurrently, provided concurrent calls are
/// given distinct resources and the schema provider is safe for concurrent reads.
/// </para>
/// </remarks>
public sealed class DataQualityPipeline
{
    // Discriminators of the resource keys this pipeline derives, distinct so element choices never echo resource ones.
    private const uint ResourceDiscriminator = 0;
    private const uint ElementDiscriminator = 1;

    private readonly int _seed;
    private readonly FaultDecisions _decisions;
    private readonly IFhirSchemaProvider _schemaProvider;
    private readonly (FaultKind Fault, double Probability)[] _faults;
    private readonly string? _localCodeSystem;

    /// <summary>Creates a pipeline injecting each fault with probability <c>min(1, rate * scale)</c> per resource.</summary>
    /// <param name="seed">The seed of every decision and choice.</param>
    /// <param name="schemaProvider">The schema that types the resource's elements.</param>
    /// <param name="rates">The rate of each fault to inject, in [0, 1]; faults absent are not injected.</param>
    /// <param name="scale">A non-negative multiplier of every rate.</param>
    /// <param name="localCodeSystem">
    /// The absolute URI of the local code system <see cref="FaultKind.CodeSystemFallback"/> writes; required when that
    /// fault's effective probability (its rate times <paramref name="scale"/>) is positive.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="schemaProvider"/> or <paramref name="rates"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="rates"/> contains a defined fault not in <see cref="SupportedFaults"/> (even at rate 0),
    /// <paramref name="localCodeSystem"/> is not absolute, or <see cref="FaultKind.CodeSystemFallback"/> has a positive
    /// effective probability and <paramref name="localCodeSystem"/> is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="rates"/> contains a value that is not a defined <see cref="FaultKind"/>, a rate is outside [0, 1],
    /// or <paramref name="scale"/> is negative or not finite.
    /// </exception>
    public DataQualityPipeline(
        int seed,
        IFhirSchemaProvider schemaProvider,
        IReadOnlyDictionary<FaultKind, double> rates,
        double scale = 1,
        Uri? localCodeSystem = null)
    {
        ArgumentNullException.ThrowIfNull(schemaProvider);
        ArgumentNullException.ThrowIfNull(rates);
        if (!(scale >= 0 && double.IsFinite(scale)))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "The scale must be a finite non-negative number.");
        }

        // One pass validates and keeps the faults with a positive effective probability, which are then put in ascending
        // fault order, so the outcome never depends on the dictionary's enumeration order.
        var faults = new List<(FaultKind Fault, double Probability)>(rates.Count);
        foreach ((FaultKind fault, double rate) in rates)
        {
            if (!Enum.IsDefined(fault))
            {
                throw new ArgumentOutOfRangeException(nameof(rates), fault, "Unknown data-quality fault.");
            }

            if (!SingleResourceFaults.Supported.Contains(fault))
            {
                throw new ArgumentException($"Fault {fault} is not applied to a single resource; the cohort engine applies it.", nameof(rates));
            }

            if (!(rate >= 0 && rate <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(rates), rate, $"The rate of {fault} must be in [0, 1].");
            }

            double probability = Math.Min(1, rate * scale);
            if (probability > 0)
            {
                faults.Add((fault, probability));
            }
        }

        faults.Sort((first, second) => first.Fault.CompareTo(second.Fault));
        _faults = [.. faults];

        if (localCodeSystem is { IsAbsoluteUri: false })
        {
            throw new ArgumentException("The local code system must be an absolute URI.", nameof(localCodeSystem));
        }

        if (localCodeSystem is null && _faults.Any(rate => rate.Fault == FaultKind.CodeSystemFallback))
        {
            throw new ArgumentException($"{FaultKind.CodeSystemFallback} has a positive effective probability, so a local code system is required.", nameof(localCodeSystem));
        }

        _seed = seed;
        _decisions = new FaultDecisions(unchecked((ulong)seed));
        _schemaProvider = schemaProvider;
        _localCodeSystem = localCodeSystem?.OriginalString;
    }

    /// <summary>The faults this pipeline can inject, in ascending order.</summary>
    public static IReadOnlyList<FaultKind> SupportedFaults => SingleResourceFaults.Supported;

    /// <summary>Injects the decided faults into <paramref name="resource"/> in place and returns a manifest of every change.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="resource"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="resource"/> has no id, or an id that is not a non-empty JSON string (the id keys its decisions);
    /// its <c>resourceType</c> is not a string naming a type of the schema provider; or it is tagged with a FHIR version
    /// other than the schema provider's.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A chosen element does not hold what its fault changes; the message names the element, and the resource is unchanged.
    /// </exception>
    public MutationManifest Apply(ResourceJsonNode resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        // The element tree is cached; the caller may have changed the JSON since it was built, and targets in a stale tree
        // would point at detached nodes, reporting changes the resource never receives.
        resource.InvalidateCaches();

        // Read raw, as ResourceJsonNode.Id throws InvalidOperationException on an id that is not a string.
        JsonNode? idNode = resource.MutableNode["id"];
        string? id = idNode is JsonValue idValue && idValue.TryGetValue(out string? idText) ? idText : null;
        if (string.IsNullOrEmpty(id))
        {
            throw new ArgumentException(
                $"The resource needs a non-empty string id, not {idNode?.ToJsonString() ?? "none"}: fault decisions are keyed by its type and id.",
                nameof(resource));
        }

        // Untagged and Unspecified resources are typed by the schema provider as they are.
        if (resource.FhirVersion is { } version && version != FhirVersion.Unspecified && version != _schemaProvider.Version)
        {
            throw new ArgumentException(
                $"The resource is tagged FHIR {version}, but the schema provider is FHIR {_schemaProvider.Version}.",
                nameof(resource));
        }

        // An unknown type has no typed elements, so it would silently report zero faults at any rate. The raw value is
        // checked ordinally: ResourceType strips a prefix and the provider's name set may ignore case.
        JsonNode? typeNode = resource.MutableNode["resourceType"];
        string? rawType = typeNode is JsonValue typeValue && typeValue.TryGetValue(out string? text) ? text : null;
        if (rawType is null || !_schemaProvider.ResourceTypeNames.Any(name => string.Equals(name, rawType, StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                $"Resource type '{rawType ?? typeNode?.ToJsonString()}' is not defined by the FHIR {_schemaProvider.Version} schema provider.",
                nameof(resource));
        }

        string identity = $"{resource.ResourceType}/{id}";
        ulong resourceKey = FaultDecisions.ResourceKey(ResourceDiscriminator, 0, identity);
        IElement root = resource.ToElement(_schemaProvider);

        // Every target is chosen before any changes, in the resource as given.
        var targets = new List<(FaultKind Fault, IElement Target)>();
        foreach ((FaultKind fault, double probability) in _faults)
        {
            if (_decisions.Decide(resourceKey, fault, probability)
                && SingleResourceFaults.Candidates(fault, root, _localCodeSystem) is { Count: > 0 } candidates)
            {
                targets.Add((fault, candidates[_decisions.Choose(resourceKey, fault, candidates.Count)]));
            }
        }

        // Every change is then prepared, and only then written, so a target that cannot take its fault fails the call
        // before the resource is touched.
        var changes = new List<(MutationRecord Record, Action Write)>();
        foreach ((FaultKind fault, IElement target) in targets)
        {
            if (changes.Any(change => Overlaps(change.Record.Path, target.Location)))
            {
                continue;
            }

            ulong elementKey = FaultDecisions.ResourceKey(ElementDiscriminator, 0, $"{identity}|{target.Location}");
            changes.Add(SingleResourceFaults.Prepare(fault, target, count => _decisions.Choose(elementKey, fault, count), _localCodeSystem));
        }

        try
        {
            foreach ((_, Action write) in changes)
            {
                write();
            }
        }
        finally
        {
            resource.InvalidateCaches();
        }

        return new MutationManifest(id, _seed, [.. changes.Select(change => change.Record)]);
    }

    // Whether one location is, contains or lies within the other.
    private static bool Overlaps(string first, string second) => Within(first, second) || Within(second, first);

    private static bool Within(string location, string ancestor) =>
        location.StartsWith(ancestor, StringComparison.Ordinal)
        && (location.Length == ancestor.Length || location[ancestor.Length] is '.' or '[');
}
