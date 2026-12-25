// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a lab or microbiology specimen, told apart by profile, as one compact JSON object (no trailing newline) by
/// copying precompiled UTF-8 template segments and filling typed slots between them. Key order is fixed:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], type{coding[{system,code,display}]},
/// subject{reference}, collection{collectedDateTime}</c>. Stateless after construction, so one
/// instance is thread-safe.
/// </summary>
internal sealed class SpecimenEmitter
{
    private readonly byte[] _afterId;
    private readonly byte[] _afterIdentifierValue;
    private readonly int _fixedLength;

    /// <param name="profile">The specimen profile.</param>
    /// <param name="identifierSystem">The specimen identifier system.</param>
    /// <param name="typeSystem">The code system of <see cref="SpecimenValues.TypeCode"/>.</param>
    /// <exception cref="ArgumentException">A canonical is empty.</exception>
    public SpecimenEmitter(string profile, string identifierSystem, string typeSystem)
    {
        _afterId = BuildIdentityPrefix(profile, identifierSystem);

        var afterIdentifierValue = new ArrayBufferWriter<byte>();
        afterIdentifierValue.Write("\"}],\"type\":{\"coding\":[{\"system\":\""u8);
        AppendEscaped(afterIdentifierValue, typeSystem);
        afterIdentifierValue.Write("\",\"code\":\""u8);
        _afterIdentifierValue = afterIdentifierValue.WrittenSpan.ToArray();

        _fixedLength = Head.Length + _afterId.Length + _afterIdentifierValue.Length + AfterTypeCode.Length
            + AfterTypeDisplay.Length + AfterPatient.Length + Tail.Length + IsoInstantWriter.SecondLength;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Specimen\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterTypeCode => "\",\"display\":\""u8;

    private static ReadOnlySpan<byte> AfterTypeDisplay => "\"}]},\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"collection\":{\"collectedDateTime\":\""u8;

    private static ReadOnlySpan<byte> Tail => "\"}}"u8;

    /// <exception cref="ArgumentException">A string value is empty.</exception>
    public void Write(in SpecimenValues values, IBufferWriter<byte> output)
    {
        int maxLength = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + SlotLength(values.TypeCode)
            + SlotLength(values.TypeDisplay)
            + SlotLength(values.PatientId);
        Span<byte> span = output.GetSpan(maxLength);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(_afterIdentifierValue, span, ref position);
        AppendString(values.TypeCode, span, ref position);
        Append(AfterTypeCode, span, ref position);
        AppendString(values.TypeDisplay, span, ref position);
        Append(AfterTypeDisplay, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        position += IsoInstantWriter.Write(values.CollectedEpoch, values.CollectedPrecision, span[position..]);
        Append(Tail, span, ref position);

        output.Advance(position);
    }
}
