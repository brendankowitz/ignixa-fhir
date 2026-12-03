// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// Derives the business identifier values resources carry beside their ids: source-style keys that are unique per
/// identifier system by construction, with no hashing and no random draws. Values are frozen.
/// </summary>
/// <remarks>
/// <para>
/// A patient's medical record number (<see cref="MedicalRecordNumber"/>) is a seed-dependent base plus the patient
/// index, so no two patients of a run share one; it has at least nine digits. A Patient's identifier is that number; an encounter's is
/// <see cref="Format"/>ted below; a condition's or procedure's is its encounter's identifier, a hyphen and its 1-based
/// sequence within the encounter and kind; the Organization's is the facility index.
/// </para>
/// <para>
/// Every other identifier is <c>{prefix}-{kind:D2}[-{field}]*[-{tail}]</c>: the prefix is the medical record number
/// (patient-scoped kinds) or the facility index (Location and Medication kinds), the kind is the frozen
/// <see cref="ResourceKind"/> value as two digits, the fields are the resource's local-key tuple (stay ordinal, event or
/// round index, child indices) as canonical non-negative decimals, and the tail is the catalog key the resource charts
/// (an item code, a unit key, an ingredient set). Each kind has one fixed shape (<see cref="ShapeOf"/>), enforced here.
/// </para>
/// <para>
/// Why that is injective per system: the prefix has no hyphen, so the first hyphen ends it; the fixed-width kind field
/// separates kinds that share a system; the kind fixes how many hyphen-free fields follow, so they are recovered
/// exactly; and what remains is either nothing or a hyphen and the tail, which may contain hyphens because it is last.
/// Distinct tuples therefore give distinct strings, and since every provider passes the tuple its resource's id is keyed
/// by (stay, index, child, code), identifiers are as unique as ids.
/// </para>
/// </remarks>
internal static class BusinessIdentifiers
{
    private const ulong RecordNumberDomain = 0x636F686F72746D72UL;

    // Medical record numbers start in [10^8, 5·10^8), so they have 9 digits for the first 5·10^8 patients and never fewer:
    // no generated number can fall in the 8-digit space real-world record ids commonly use.
    private const long RecordNumberBase = 100_000_000;
    private const ulong RecordNumberOffsets = 400_000_000;

    private const int StackChars = 256;

    /// <summary>
    /// The medical record number of patient <paramref name="patient"/>: a base fixed by <paramref name="seed"/> plus the
    /// patient index, so distinct patients of a run never share one.
    /// </summary>
    /// <exception cref="OverflowException">The patient index is within 5·10^8 of <see cref="long.MaxValue"/>.</exception>
    public static long MedicalRecordNumber(ulong seed, long patient) =>
        checked(RecordNumberBase + (long)(StableHash.Mix(seed ^ RecordNumberDomain) % RecordNumberOffsets) + patient);

    /// <summary>Whether identifiers of <paramref name="kind"/> are built by <see cref="Format"/>.</summary>
    public static bool IsFormatted(ResourceKind kind) => Shape(kind) is not null;

    /// <summary>The number of fields and whether a tail is allowed in identifiers of <paramref name="kind"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is not built by <see cref="Format"/>.</exception>
    public static (int Arity, bool Tail) ShapeOf(ResourceKind kind) =>
        Shape(kind) ?? throw new ArgumentException($"Identifiers of {kind} are not formatted from a tuple.", nameof(kind));

    /// <summary>
    /// Formats <c>{prefix}-{kind:D2}[-{field}]*[-{tail}]</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is not formatted here, the field count differs from its
    /// arity, or a tail is given to a kind without one.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The prefix or a field is negative.</exception>
    public static string Format(long prefix, ResourceKind kind, ReadOnlySpan<int> fields, string? tail)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(prefix);
        (int arity, bool allowsTail) = ShapeOf(kind);
        if (fields.Length != arity)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Identifiers of {kind} have {arity} fields but {fields.Length} were given."), nameof(fields));
        }

        if (tail is not null && !allowsTail)
        {
            throw new ArgumentException($"Identifiers of {kind} have no tail.", nameof(tail));
        }

        int length = Digits((ulong)prefix) + 3;
        foreach (int field in fields)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(field, nameof(fields));
            length += 1 + Digits((ulong)field);
        }

        if (tail is not null)
        {
            length += 1 + tail.Length;
        }

        Span<char> chars = length <= StackChars ? stackalloc char[StackChars] : new char[length];
        int position = 0;
        Write(prefix, chars, ref position);
        chars[position++] = '-';
        chars[position++] = (char)('0' + ((int)kind / 10));
        chars[position++] = (char)('0' + ((int)kind % 10));
        foreach (int field in fields)
        {
            chars[position++] = '-';
            Write(field, chars, ref position);
        }

        if (tail is not null)
        {
            chars[position++] = '-';
            tail.CopyTo(chars[position..]);
            position += tail.Length;
        }

        return new string(chars[..position]);
    }

    // The local-key tuple of each kind: (stay) for encounters; (stay, event) or (stay, event, child[, grandchild]) for
    // events; (stay, round) plus the item code for charted rounds and lab results; a tail alone for reference kinds.
    private static (int Arity, bool Tail)? Shape(ResourceKind kind) => kind switch
    {
        ResourceKind.Location or ResourceKind.MedicationCatalogEntry or ResourceKind.CompoundMedication => (0, true),
        ResourceKind.HospitalEncounter or ResourceKind.EdEncounter or ResourceKind.IcuEncounter => (1, false),
        ResourceKind.LabSpecimen or ResourceKind.MicrobiologySpecimen or ResourceKind.MicrobiologyTestObservation => (2, false),
        ResourceKind.MedicationRequest or ResourceKind.EdMedicationDispense or ResourceKind.EdMedicationStatement => (2, false),
        ResourceKind.IcuMedicationAdministration or ResourceKind.IcuProcedureDatetimeObservation => (2, false),
        ResourceKind.HospitalMedicationDispense or ResourceKind.HospitalMedicationAdministration => (3, false),
        ResourceKind.MicrobiologyOrganismObservation => (3, false),
        ResourceKind.MicrobiologySusceptibilityObservation => (4, false),
        ResourceKind.LabObservation or ResourceKind.EdObservation or ResourceKind.EdVitalSignsObservation => (2, true),
        ResourceKind.IcuChartObservation or ResourceKind.IcuOutputObservation => (2, true),
        _ => null,
    };

    private static int Digits(ulong value)
    {
        int digits = 1;
        while (value >= 10)
        {
            value /= 10;
            digits++;
        }

        return digits;
    }

    private static void Write(long value, Span<char> destination, ref int position)
    {
        value.TryFormat(destination[position..], out int written, default, CultureInfo.InvariantCulture);
        position += written;
    }
}
