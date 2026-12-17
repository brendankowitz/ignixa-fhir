// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a Location as one compact JSON object (no trailing newline) by copying precompiled UTF-8 template segments
/// and filling typed slots between them. Key order is fixed and follows the FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], status "active", name, mode "instance",
/// type?[{coding[{system v3-RoleCode, code, display}]}], physicalType{coding[{system location-physical-type, code,
/// display}]}, managingOrganization{reference}, partOf?{reference}</c>; keys marked <c>?</c> are absent when their
/// values are null. Stateless after construction, so one instance is thread-safe.
/// </summary>
internal sealed class LocationEmitter
{
    private readonly byte[] _afterId;
    private readonly int _fixedLength;

    public LocationEmitter(ReferenceShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        _afterId = BuildIdentityPrefix(shape.LocationProfile, shape.LocationIdentifierSystem);
        _fixedLength = Head.Length + _afterId.Length + IdentifierClose.Length + StatusAndNameOpen.Length + AfterName.Length + PhysicalTypeOpen.Length
            + CodingAfterCode.Length + AfterPhysicalType.Length + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Location\",\"id\":\""u8;

    private static ReadOnlySpan<byte> StatusAndNameOpen => ",\"status\":\"active\",\"name\":\""u8;

    private static ReadOnlySpan<byte> AfterName => "\",\"mode\":\"instance\""u8;

    private static ReadOnlySpan<byte> TypeOpen =>
        ",\"type\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-RoleCode\",\"code\":\""u8;

    private static ReadOnlySpan<byte> TypeClose => "\"}]}]"u8;

    private static ReadOnlySpan<byte> PhysicalTypeOpen =>
        ",\"physicalType\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/location-physical-type\",\"code\":\""u8;

    private static ReadOnlySpan<byte> CodingAfterCode => "\",\"display\":\""u8;

    private static ReadOnlySpan<byte> AfterPhysicalType => "\"}]},\"managingOrganization\":{\"reference\":\"Organization/"u8;

    private static ReadOnlySpan<byte> PartOfOpen => "\"},\"partOf\":{\"reference\":\"Location/"u8;

    private static ReadOnlySpan<byte> Tail => "\"}}"u8;

    /// <exception cref="ArgumentException">Only one of the type code and display is set, or a string value is empty
    /// (absence is null).</exception>
    public void Write(in LocationValues values, IBufferWriter<byte> output)
    {
        Span<byte> span = output.GetSpan(MaxLength(in values));

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(IdentifierClose, span, ref position);
        Append(StatusAndNameOpen, span, ref position);
        AppendString(values.Name, span, ref position);
        Append(AfterName, span, ref position);

        if (values.TypeCode is not null)
        {
            Append(TypeOpen, span, ref position);
            AppendString(values.TypeCode, span, ref position);
            Append(CodingAfterCode, span, ref position);
            AppendString(values.TypeDisplay!, span, ref position);
            Append(TypeClose, span, ref position);
        }

        Append(PhysicalTypeOpen, span, ref position);
        AppendString(values.PhysicalTypeCode, span, ref position);
        Append(CodingAfterCode, span, ref position);
        AppendString(values.PhysicalTypeDisplay, span, ref position);
        Append(AfterPhysicalType, span, ref position);
        AppendString(values.ManagingOrganizationId, span, ref position);

        if (values.PartOfId is not null)
        {
            Append(PartOfOpen, span, ref position);
            AppendString(values.PartOfId, span, ref position);
        }

        Append(Tail, span, ref position);

        output.Advance(position);
    }

    // Mirrors Write branch for branch, so the requested span always covers every byte written.
    private int MaxLength(in LocationValues values)
    {
        if ((values.TypeCode is null) != (values.TypeDisplay is null))
        {
            throw new ArgumentException(
                "values.TypeCode and values.TypeDisplay must both be set or both be null.",
                values.TypeCode is null ? "values.TypeCode" : "values.TypeDisplay");
        }

        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + SlotLength(values.Name)
            + SlotLength(values.PhysicalTypeCode)
            + SlotLength(values.PhysicalTypeDisplay)
            + SlotLength(values.ManagingOrganizationId);

        if (values.TypeCode is not null)
        {
            length += TypeOpen.Length + SlotLength(values.TypeCode) + CodingAfterCode.Length + SlotLength(values.TypeDisplay!)
                + TypeClose.Length;
        }

        if (values.PartOfId is not null)
        {
            length += PartOfOpen.Length + SlotLength(values.PartOfId);
        }

        return length;
    }
}
