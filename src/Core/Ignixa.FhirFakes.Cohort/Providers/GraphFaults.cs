// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// How the graph faults change what is emitted around a resource. A dropped link leaves an optional element out. A
/// duplicate is a second resource of the same kind, written right after its original and referenced by nothing: an exact
/// duplicate repeats the original under the id of its local key plus <see cref="ExactDuplicateSuffix"/>; a duplicate
/// identifier keeps the original's identifier and decisions under the id of its local key plus
/// <see cref="DuplicateIdentifierSuffix"/>, with a re-drawn value. A copy repeats the original's decisions because it is
/// written through <see cref="ResourceFaults.Copy"/>, which keeps the original's resource key.
/// </summary>
internal static class GraphFaults
{
    /// <summary>Appended to an original's local key to derive its exact duplicate's id.</summary>
    public const string ExactDuplicateSuffix = "#dup";

    /// <summary>Appended to an original's local key to derive its duplicate identifier's id.</summary>
    public const string DuplicateIdentifierSuffix = "#dupid";

    /// <summary>An optional coded element, or none when <see cref="FaultKind.DroppedOptionalLink"/> drops it.</summary>
    public static CodedValue? Optional(in ResourceFaults faults, CodedValue? element) =>
        element is not null && faults.Inject(FaultKind.DroppedOptionalLink) ? null : element;

    /// <summary>
    /// The value of a <see cref="FaultKind.DuplicateIdentifier"/> copy: a fresh draw from the item's distribution (from the
    /// fault's own hash, never a provider draw), moved up one unit in its last place if it would repeat the original's
    /// <paramref name="written"/> value, so the copy's content always differs.
    /// </summary>
    public static ScaledDecimal Redrawn(in ResourceFaults faults, MeasuredItem item, DecimalLiteral? written)
    {
        ScaledDecimal redrawn = item.Sample(faults.Draw(FaultKind.DuplicateIdentifier));
        return written is { FloatNoise: false } exact && exact.Value.CompareTo(redrawn) == 0
            ? new ScaledDecimal(redrawn.Units == long.MaxValue ? redrawn.Units - 1 : redrawn.Units + 1, redrawn.Scale)
            : redrawn;
    }
}
