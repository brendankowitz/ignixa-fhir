// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Runtime.CompilerServices;
using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Terminology;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes the quantities the observation emitters share, in FHIR R4 element order: a Quantity
/// <c>{value, comparator?, unit?, system?, code?}</c>, the UCUM <c>system</c> written exactly when the unit code is, and an
/// Observation's <c>referenceRange[{low?, high?}]</c> whose bounds carry the result's unit. Every string is sized by the
/// <c>MaxLength</c> members before a span is requested, which is also where an empty one is rejected.
/// </summary>
internal static class QuantityTemplate
{
    private static ReadOnlySpan<byte> QuantityOpen => "{\"value\":"u8;

    private static ReadOnlySpan<byte> ComparatorOpen => ",\"comparator\":\""u8;

    private static ReadOnlySpan<byte> UnitOpen => ",\"unit\":\""u8;

    private static readonly byte[] UnitCodeOpen = Encoding.UTF8.GetBytes($",\"system\":\"{CodeSystems.Ucum}\",\"code\":\"");

    private static ReadOnlySpan<byte> StringClose => "\""u8;

    private static ReadOnlySpan<byte> QuantityClose => "}"u8;

    private static ReadOnlySpan<byte> ReferenceRangeOpen => ",\"referenceRange\":[{"u8;

    private static ReadOnlySpan<byte> LowKey => "\"low\":"u8;

    private static ReadOnlySpan<byte> BoundSeparator => ","u8;

    private static ReadOnlySpan<byte> HighKey => "\"high\":"u8;

    private static ReadOnlySpan<byte> ReferenceRangeClose => "}]"u8;

    /// <summary>The most bytes <see cref="AppendQuantity"/> writes for a quantity of <paramref name="unit"/>, <paramref name="unitCode"/>
    /// and <paramref name="comparator"/> (each null for none), sized even when no quantity is written so an empty one never
    /// passes silently.</summary>
    /// <exception cref="ArgumentException">A string is empty.</exception>
    public static int MaxLength(
        string? unit,
        string? unitCode,
        string? comparator = null,
        [CallerArgumentExpression(nameof(unit))] string? unitName = null,
        [CallerArgumentExpression(nameof(unitCode))] string? unitCodeName = null,
        [CallerArgumentExpression(nameof(comparator))] string? comparatorName = null) =>
        QuantityOpen.Length + DecimalLiteral.MaxFormattedLength + QuantityClose.Length
        + (comparator is null ? 0 : ComparatorOpen.Length + SlotLength(comparator, comparatorName) + StringClose.Length)
        + (unit is null ? 0 : UnitOpen.Length + SlotLength(unit, unitName) + StringClose.Length)
        + (unitCode is null ? 0 : UnitCodeOpen.Length + SlotLength(unitCode, unitCodeName) + StringClose.Length);

    /// <summary>The most bytes <see cref="AppendRange"/> writes for these bounds, each quantity at most <paramref name="quantityLength"/>
    /// (<see cref="MaxLength"/>): 0 without a bound.</summary>
    public static int RangeMaxLength(bool low, bool high, int quantityLength)
    {
        if (!low && !high)
        {
            return 0;
        }

        return ReferenceRangeOpen.Length + ReferenceRangeClose.Length
            + (low ? LowKey.Length + quantityLength : 0)
            + (low && high ? BoundSeparator.Length : 0)
            + (high ? HighKey.Length + quantityLength : 0);
    }

    public static void AppendQuantity(
        DecimalLiteral value, string? unit, string? unitCode, Span<byte> destination, ref int position, string? comparator = null)
    {
        Append(QuantityOpen, destination, ref position);
        position += value.Format(destination[position..]);
        if (comparator is not null)
        {
            Append(ComparatorOpen, destination, ref position);
            AppendString(comparator, destination, ref position);
            Append(StringClose, destination, ref position);
        }

        if (unit is not null)
        {
            Append(UnitOpen, destination, ref position);
            AppendString(unit, destination, ref position);
            Append(StringClose, destination, ref position);
        }

        if (unitCode is not null)
        {
            Append(UnitCodeOpen, destination, ref position);
            AppendString(unitCode, destination, ref position);
            Append(StringClose, destination, ref position);
        }

        Append(QuantityClose, destination, ref position);
    }

    /// <summary>Appends <c>,"referenceRange":[{…}]</c> with the bounds that are set, in the result's unit; nothing without a bound.</summary>
    public static void AppendRange(
        ScaledDecimal? low, ScaledDecimal? high, string? unit, string? unitCode, Span<byte> destination, ref int position)
    {
        if (low is null && high is null)
        {
            return;
        }

        Append(ReferenceRangeOpen, destination, ref position);
        if (low is { } lower)
        {
            Append(LowKey, destination, ref position);
            AppendQuantity(lower, unit, unitCode, destination, ref position);
            if (high.HasValue)
            {
                Append(BoundSeparator, destination, ref position);
            }
        }

        if (high is { } upper)
        {
            Append(HighKey, destination, ref position);
            AppendQuantity(upper, unit, unitCode, destination, ref position);
        }

        Append(ReferenceRangeClose, destination, ref position);
    }
}
