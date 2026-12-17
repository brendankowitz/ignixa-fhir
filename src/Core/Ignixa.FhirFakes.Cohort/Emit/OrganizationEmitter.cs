// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a facility Organization as one compact JSON object (no trailing newline) by copying precompiled UTF-8
/// template segments and filling typed slots between them. Key order is fixed and follows the FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], active true,
/// type[{coding[{system organization-type, code prov, display}]}], name</c>. Stateless after construction, so one
/// instance is thread-safe.
/// </summary>
internal sealed class OrganizationEmitter
{
    private readonly byte[] _afterId;
    private readonly int _fixedLength;

    public OrganizationEmitter(ReferenceShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        _afterId = BuildIdentityPrefix(shape.OrganizationProfile, shape.OrganizationIdentifierSystem);
        _fixedLength = Head.Length + _afterId.Length + AfterIdentifierValue.Length + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Organization\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterIdentifierValue =>
        "\"}],\"active\":true,\"type\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/organization-type\",\"code\":\"prov\",\"display\":\"Healthcare Provider\"}]}],\"name\":\""u8;

    private static ReadOnlySpan<byte> Tail => "\"}"u8;

    /// <exception cref="ArgumentException">A string value is empty.</exception>
    public void Write(in OrganizationValues values, IBufferWriter<byte> output)
    {
        int maxLength = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + SlotLength(values.Name);
        Span<byte> span = output.GetSpan(maxLength);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(AfterIdentifierValue, span, ref position);
        AppendString(values.Name, span, ref position);
        Append(Tail, span, ref position);

        output.Advance(position);
    }
}
