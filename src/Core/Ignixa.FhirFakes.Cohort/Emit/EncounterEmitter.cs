// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Terminology;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a finished encounter as one compact JSON object (no trailing newline) by copying
/// precompiled UTF-8 template segments and filling typed slots between them. Key order is fixed and
/// follows the FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{use "usual",system,value,assigner?{reference}}], status,
/// class{system,code,display}, type?[{coding[{system,code,display}]}], serviceType?{coding[…]}, priority?{coding[…]},
/// subject{reference}, period{start,end}, hospitalization?{admitSource?{coding[{system,code,display}]},
/// dischargeDisposition?{…}}, location?[{location{reference}, period{start,end}}], serviceProvider?{reference},
/// partOf?{reference}</c>; keys marked <c>?</c> are absent when their values are null, and <c>hospitalization</c> is absent
/// when both of its codes are. The class display is the v3-ActCode display of its code. Stateless after construction, so
/// one instance is thread-safe.
/// </summary>
internal sealed class EncounterEmitter
{
    private readonly byte[] _afterProfile;
    private readonly byte[] _typeOpen;
    private readonly byte[] _serviceTypeOpen;
    private readonly byte[] _priorityOpen;
    private readonly byte[] _admitSourceOpen;
    private readonly byte[] _dischargeDispositionOpen;
    private readonly int _fixedLength;

    public EncounterEmitter(EncounterShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);

        var afterProfile = new ArrayBufferWriter<byte>();
        afterProfile.Write("\"]},\"identifier\":[{\"use\":\"usual\",\"system\":\""u8);
        AppendEscaped(afterProfile, shape.IdentifierSystem);
        afterProfile.Write("\",\"value\":\""u8);
        _afterProfile = afterProfile.WrittenSpan.ToArray();

        _typeOpen = BuildCodingOpen(",\"type\":[{\"coding\":[{\"system\":\""u8, shape.TypeSystem);
        _serviceTypeOpen = BuildCodingOpen(",\"serviceType\":{\"coding\":[{\"system\":\""u8, shape.ServiceTypeSystem);
        _priorityOpen = BuildCodingOpen(",\"priority\":{\"coding\":[{\"system\":\""u8, shape.PrioritySystem);
        _admitSourceOpen = BuildCodingOpen("\"admitSource\":{\"coding\":[{\"system\":\""u8, shape.AdmitSourceSystem);
        _dischargeDispositionOpen = BuildCodingOpen(
            "\"dischargeDisposition\":{\"coding\":[{\"system\":\""u8, shape.DischargeDispositionSystem);

        _fixedLength = Head.Length + MetaOpen.Length + _afterProfile.Length + IdentifierValueClose.Length + ClassOpen.Length + ClassClose.Length
            + SubjectOpen.Length + PeriodStartOpen.Length + PeriodEndOpen.Length + PeriodClose.Length + Tail.Length
            + (2 * IsoInstantWriter.SecondLength);
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Encounter\",\"id\":\""u8;

    private static ReadOnlySpan<byte> MetaOpen => "\",\"meta\":{\"profile\":[\""u8;

    private static ReadOnlySpan<byte> IdentifierValueClose => "\""u8;

    private static ReadOnlySpan<byte> AssignerOpen => ",\"assigner\":{\"reference\":\"Organization/"u8;

    private static ReadOnlySpan<byte> AssignerClose => "\"}"u8;

    private static readonly byte[] ClassOpen = Encoding.UTF8.GetBytes(
        $"}}],\"status\":\"finished\",\"class\":{{\"system\":\"{CodeSystems.V3ActCode}\",\"code\":\"");

    private static ReadOnlySpan<byte> ClassClose => "\"}"u8;

    private static ReadOnlySpan<byte> TypeClose => "\"}]}]"u8;

    private static ReadOnlySpan<byte> CodingClose => "\"}]}"u8;

    private static ReadOnlySpan<byte> CodingAfterCode => "\",\"display\":\""u8;

    private static ReadOnlySpan<byte> SubjectOpen => ",\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> PeriodStartOpen => "\"},\"period\":{\"start\":\""u8;

    private static ReadOnlySpan<byte> PeriodEndOpen => "\",\"end\":\""u8;

    private static ReadOnlySpan<byte> PeriodClose => "\"}"u8;

    private static ReadOnlySpan<byte> HospitalizationOpen => ",\"hospitalization\":{"u8;

    private static ReadOnlySpan<byte> Separator => ","u8;

    private static ReadOnlySpan<byte> HospitalizationClose => "}"u8;

    private static ReadOnlySpan<byte> LocationsOpen => ",\"location\":["u8;

    private static ReadOnlySpan<byte> LocationOpen => "{\"location\":{\"reference\":\"Location/"u8;

    private static ReadOnlySpan<byte> LocationPeriodOpen => "\"},\"period\":{\"start\":\""u8;

    private static ReadOnlySpan<byte> LocationClose => "\"}}"u8;

    private static ReadOnlySpan<byte> LocationsClose => "]"u8;

    private static ReadOnlySpan<byte> ServiceProviderOpen => ",\"serviceProvider\":{\"reference\":\"Organization/"u8;

    private static ReadOnlySpan<byte> PartOfOpen => ",\"partOf\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> ReferenceClose => "\"}"u8;

    private static ReadOnlySpan<byte> Tail => "}"u8;

    /// <exception cref="ArgumentException"><see cref="EncounterValues.ClassCode"/> is not
    /// <c>IMP</c>, <c>EMER</c> or <c>ACUTE</c>, the period or a location period ends before it starts,
    /// <see cref="EncounterValues.Locations"/> is empty (FHIR forbids an empty array; absence is null), or a
    /// string value is empty (absence is null).</exception>
    public void Write(in EncounterValues values, IBufferWriter<byte> output)
    {
        ReadOnlySpan<byte> classCode = ClassCodeAndDisplay(values.ClassCode);
        if (values.PeriodEnd < values.PeriodStart)
        {
            throw new ArgumentException(
                $"Encounter '{values.Id}' ends ({values.PeriodEnd}) before it starts ({values.PeriodStart}).",
                $"{nameof(values)}.{nameof(values.PeriodEnd)}");
        }

        Span<byte> span = output.GetSpan(MaxLength(in values) + classCode.Length);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(MetaOpen, span, ref position);
        AppendString(values.Profile, span, ref position);
        Append(_afterProfile, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(IdentifierValueClose, span, ref position);
        if (values.IdentifierAssignerId is not null)
        {
            Append(AssignerOpen, span, ref position);
            AppendString(values.IdentifierAssignerId, span, ref position);
            Append(AssignerClose, span, ref position);
        }

        Append(ClassOpen, span, ref position);
        Append(classCode, span, ref position);
        Append(ClassClose, span, ref position);

        if (values.Type is { } type)
        {
            AppendCoding(_typeOpen, type, TypeClose, span, ref position);
        }

        if (values.ServiceType is { } serviceType)
        {
            AppendCoding(_serviceTypeOpen, serviceType, CodingClose, span, ref position);
        }

        if (values.Priority is { } priority)
        {
            AppendCoding(_priorityOpen, priority, CodingClose, span, ref position);
        }

        Append(SubjectOpen, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(PeriodStartOpen, span, ref position);
        position += IsoInstantWriter.Write(values.PeriodStart, TimePrecision.Second, span[position..]);
        Append(PeriodEndOpen, span, ref position);
        position += IsoInstantWriter.Write(values.PeriodEnd, TimePrecision.Second, span[position..]);
        Append(PeriodClose, span, ref position);

        if (values.AdmitSource is not null || values.DischargeDisposition is not null)
        {
            Append(HospitalizationOpen, span, ref position);
            if (values.AdmitSource is { } admitSource)
            {
                AppendCoding(_admitSourceOpen, admitSource, CodingClose, span, ref position);
                if (values.DischargeDisposition is not null)
                {
                    Append(Separator, span, ref position);
                }
            }

            if (values.DischargeDisposition is { } dischargeDisposition)
            {
                AppendCoding(_dischargeDispositionOpen, dischargeDisposition, CodingClose, span, ref position);
            }

            Append(HospitalizationClose, span, ref position);
        }

        if (values.Locations is { } locations)
        {
            Append(LocationsOpen, span, ref position);
            for (int i = 0; i < locations.Count; i++)
            {
                if (i > 0)
                {
                    Append(Separator, span, ref position);
                }

                EncounterLocation location = locations[i];
                Append(LocationOpen, span, ref position);
                AppendString(location.LocationId, span, ref position);
                Append(LocationPeriodOpen, span, ref position);
                position += IsoInstantWriter.Write(location.PeriodStart, TimePrecision.Second, span[position..]);
                Append(PeriodEndOpen, span, ref position);
                position += IsoInstantWriter.Write(location.PeriodEnd, TimePrecision.Second, span[position..]);
                Append(LocationClose, span, ref position);
            }

            Append(LocationsClose, span, ref position);
        }

        if (values.ServiceProviderId is not null)
        {
            Append(ServiceProviderOpen, span, ref position);
            AppendString(values.ServiceProviderId, span, ref position);
            Append(ReferenceClose, span, ref position);
        }

        if (values.PartOfId is not null)
        {
            Append(PartOfOpen, span, ref position);
            AppendString(values.PartOfId, span, ref position);
            Append(ReferenceClose, span, ref position);
        }

        Append(Tail, span, ref position);

        output.Advance(position);
    }

    // The class code slot through its v3-ActCode display: the code, the display key and the display.
    private static ReadOnlySpan<byte> ClassCodeAndDisplay(string classCode, [CallerArgumentExpression(nameof(classCode))] string? name = null) => classCode switch
    {
        "IMP" => "IMP\",\"display\":\"inpatient encounter"u8,
        "EMER" => "EMER\",\"display\":\"emergency"u8,
        "ACUTE" => "ACUTE\",\"display\":\"inpatient acute"u8,
        _ => throw new ArgumentException($"Encounter class '{classCode}' is not IMP, EMER or ACUTE.", name),
    };

    // The segment before a coding's code slot: prefix, the escaped system, then the code key.
    private static byte[] BuildCodingOpen(ReadOnlySpan<byte> prefix, string system, [CallerArgumentExpression(nameof(system))] string? name = null)
    {
        var segment = new ArrayBufferWriter<byte>();
        segment.Write(prefix);
        AppendEscaped(segment, system, name);
        segment.Write("\",\"code\":\""u8);
        return segment.WrittenSpan.ToArray();
    }

    private static void AppendCoding(ReadOnlySpan<byte> open, CodedValue coding, ReadOnlySpan<byte> close, Span<byte> span, ref int position)
    {
        Append(open, span, ref position);
        AppendString(coding.Code, span, ref position);
        Append(CodingAfterCode, span, ref position);
        AppendString(coding.Display, span, ref position);
        Append(close, span, ref position);
    }

    // The names locate a missing code or display in the exception; callers pass constants, so sizing allocates nothing.
    private static int CodingLength(ReadOnlySpan<byte> open, CodedValue coding, ReadOnlySpan<byte> close, string codeName, string displayName) =>
        open.Length + SlotLength(coding.Code, codeName) + CodingAfterCode.Length + SlotLength(coding.Display, displayName) + close.Length;

    // Mirrors Write branch for branch (class code and display aside), so the requested span always covers every byte written; it also
    // validates the locations, so nothing is requested or written for an invalid row.
    private int MaxLength(in EncounterValues values)
    {
        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.Profile)
            + SlotLength(values.IdentifierValue)
            + SlotLength(values.PatientId);

        if (values.IdentifierAssignerId is not null)
        {
            length += AssignerOpen.Length + SlotLength(values.IdentifierAssignerId) + AssignerClose.Length;
        }

        if (values.Type is { } type)
        {
            length += CodingLength(
                _typeOpen,
                type,
                TypeClose,
                $"{nameof(values)}.{nameof(values.Type)}.{nameof(CodedValue.Code)}",
                $"{nameof(values)}.{nameof(values.Type)}.{nameof(CodedValue.Display)}");
        }

        if (values.ServiceType is { } serviceType)
        {
            length += CodingLength(
                _serviceTypeOpen,
                serviceType,
                CodingClose,
                $"{nameof(values)}.{nameof(values.ServiceType)}.{nameof(CodedValue.Code)}",
                $"{nameof(values)}.{nameof(values.ServiceType)}.{nameof(CodedValue.Display)}");
        }

        if (values.Priority is { } priority)
        {
            length += CodingLength(
                _priorityOpen,
                priority,
                CodingClose,
                $"{nameof(values)}.{nameof(values.Priority)}.{nameof(CodedValue.Code)}",
                $"{nameof(values)}.{nameof(values.Priority)}.{nameof(CodedValue.Display)}");
        }

        if (values.AdmitSource is not null || values.DischargeDisposition is not null)
        {
            length += HospitalizationOpen.Length + HospitalizationClose.Length;
            if (values.AdmitSource is { } admitSource)
            {
                length += CodingLength(
                    _admitSourceOpen,
                    admitSource,
                    CodingClose,
                    $"{nameof(values)}.{nameof(values.AdmitSource)}.{nameof(CodedValue.Code)}",
                    $"{nameof(values)}.{nameof(values.AdmitSource)}.{nameof(CodedValue.Display)}");
            }

            if (values.AdmitSource is not null && values.DischargeDisposition is not null)
            {
                length += Separator.Length;
            }

            if (values.DischargeDisposition is { } dischargeDisposition)
            {
                length += CodingLength(
                    _dischargeDispositionOpen,
                    dischargeDisposition,
                    CodingClose,
                    $"{nameof(values)}.{nameof(values.DischargeDisposition)}.{nameof(CodedValue.Code)}",
                    $"{nameof(values)}.{nameof(values.DischargeDisposition)}.{nameof(CodedValue.Display)}");
            }
        }

        if (values.Locations is { } locations)
        {
            if (locations.Count == 0)
            {
                throw new ArgumentException(
                    $"Encounter '{values.Id}' has an empty location list; FHIR forbids empty arrays, so absence is null.",
                    $"{nameof(values)}.{nameof(values.Locations)}");
            }

            length += LocationsOpen.Length + LocationsClose.Length + ((locations.Count - 1) * Separator.Length);
            // Indexed, as Write is: enumerating the interface would allocate an enumerator per encounter.
            for (int i = 0; i < locations.Count; i++)
            {
                EncounterLocation location = locations[i];
                if (location.PeriodEnd < location.PeriodStart)
                {
                    throw new ArgumentException(
                        $"A location of encounter '{values.Id}' ends ({location.PeriodEnd}) before it starts ({location.PeriodStart}).",
                        $"{nameof(values)}.{nameof(values.Locations)}");
                }

                length += LocationOpen.Length + SlotLength(location.LocationId, $"{nameof(values)}.{nameof(values.Locations)}.LocationId")
                    + LocationPeriodOpen.Length + PeriodEndOpen.Length + LocationClose.Length + (2 * IsoInstantWriter.SecondLength);
            }
        }

        if (values.ServiceProviderId is not null)
        {
            length += ServiceProviderOpen.Length + SlotLength(values.ServiceProviderId) + ReferenceClose.Length;
        }

        if (values.PartOfId is not null)
        {
            length += PartOfOpen.Length + SlotLength(values.PartOfId) + ReferenceClose.Length;
        }

        return length;
    }
}
