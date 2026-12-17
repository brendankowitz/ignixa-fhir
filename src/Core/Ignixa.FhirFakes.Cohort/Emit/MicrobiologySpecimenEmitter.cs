// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a microbiology specimen as one compact JSON object (no trailing newline) by copying precompiled UTF-8
/// template segments and filling typed slots between them, in FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}] (the accession number), type{coding[{system v2-0487, code, display}]}, subject{reference},
/// collection{collectedDateTime}</c>. Stateless after construction, so one instance is thread-safe.
/// </summary>
internal sealed class MicrobiologySpecimenEmitter
{
    private readonly byte[] _afterId;
    private readonly int _fixedLength;

    public MicrobiologySpecimenEmitter(string profile, string identifierSystem)
    {
        _afterId = BuildIdentityPrefix(profile, identifierSystem);
        _fixedLength = Head.Length + _afterId.Length + IdentifierClose.Length + AfterMeta.Length + AfterTypeCode.Length + AfterTypeDisplay.Length
            + AfterPatient.Length + IsoInstantWriter.SecondLength + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Specimen\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterMeta =>
        ",\"type\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v2-0487\",\"code\":\""u8;

    private static ReadOnlySpan<byte> AfterTypeCode => "\",\"display\":\""u8;

    private static ReadOnlySpan<byte> AfterTypeDisplay => "\"}]},\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"collection\":{\"collectedDateTime\":\""u8;

    private static ReadOnlySpan<byte> Tail => "\"}}"u8;

    /// <exception cref="ArgumentException">A string value is empty.</exception>
    public void Write(in MicrobiologySpecimenValues values, IBufferWriter<byte> output)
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
        Append(IdentifierClose, span, ref position);
        Append(AfterMeta, span, ref position);
        AppendString(values.TypeCode, span, ref position);
        Append(AfterTypeCode, span, ref position);
        AppendString(values.TypeDisplay, span, ref position);
        Append(AfterTypeDisplay, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        position += IsoInstantWriter.Write(values.CollectedEpoch, TimePrecision.Second, span[position..]);
        Append(Tail, span, ref position);

        output.Advance(position);
    }
}
