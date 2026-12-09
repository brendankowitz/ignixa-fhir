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
/// Writes a patient as one compact JSON object (no trailing newline) by copying precompiled UTF-8
/// template segments and filling typed slots between them. Key order is fixed and follows the FHIR
/// R4 element order: <c>resourceType, id, meta{profile}, extension?[race?, ethnicity?, birthsex?],
/// identifier[{system,value}], name[{use "official", family}], gender, birthDate, deceasedDateTime?,
/// maritalStatus?{coding[{system,code,display}]}, communication?[{language{coding[{system,code,display}]}}],
/// managingOrganization{reference}</c>; keys marked <c>?</c> are absent
/// when their values are null, and <c>extension</c> is absent when none of race, ethnicity and birth sex is set.
/// Race and ethnicity are US Core complex extensions with an <c>ombCategory</c> coding and a <c>text</c>
/// repeating its display; birth sex is the US Core simple extension with a <c>valueCode</c>. Stateless after
/// construction, so one instance is thread-safe.
/// </summary>
internal sealed class PatientEmitter
{
    private readonly byte[] _afterId;
    private readonly byte[] _identifierOpen;
    private readonly int _fixedLength;

    public PatientEmitter(PatientShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);

        _afterId = BuildMetaSegment(shape.Profile);

        var identifierOpen = new ArrayBufferWriter<byte>();
        identifierOpen.Write(",\"identifier\":[{\"system\":\""u8);
        AppendEscaped(identifierOpen, shape.IdentifierSystem);
        identifierOpen.Write("\",\"value\":\""u8);
        _identifierOpen = identifierOpen.WrittenSpan.ToArray();

        _fixedLength = Head.Length + _afterId.Length + _identifierOpen.Length + AfterIdentifierValue.Length
            + AfterFamily.Length + AfterGender.Length + IsoInstantWriter.DayLength + AfterBirthDate.Length + ManagingOrganizationOpen.Length
            + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Patient\",\"id\":\""u8;

    private static ReadOnlySpan<byte> ExtensionOpen => ",\"extension\":["u8;

    private static ReadOnlySpan<byte> ExtensionSeparator => ","u8;

    private static ReadOnlySpan<byte> ExtensionClose => "]"u8;

    // Segments naming shared terminology are encoded once from Ignixa.FhirFakes' constants.
    private static readonly byte[] RaceOpen = EncodeOmbCategoryOpen(UsCoreUrls.RaceExtension);

    private static readonly byte[] EthnicityOpen = EncodeOmbCategoryOpen(UsCoreUrls.EthnicityExtension);

    private static ReadOnlySpan<byte> CodingAfterCode => "\",\"display\":\""u8;

    private static ReadOnlySpan<byte> OmbAfterDisplay => "\"}},{\"url\":\"text\",\"valueString\":\""u8;

    private static ReadOnlySpan<byte> OmbClose => "\"}]}"u8;

    private static readonly byte[] BirthSexOpen = Encoding.UTF8.GetBytes($"{{\"url\":\"{UsCoreUrls.BirthSexExtension}\",\"valueCode\":\"");

    private static ReadOnlySpan<byte> BirthSexClose => "\"}"u8;

    private static ReadOnlySpan<byte> AfterIdentifierValue => "\"}],\"name\":[{\"use\":\"official\",\"family\":\""u8;

    private static ReadOnlySpan<byte> AfterFamily => "\"}],\"gender\":\""u8;

    private static ReadOnlySpan<byte> AfterGender => "\",\"birthDate\":\""u8;

    private static ReadOnlySpan<byte> AfterBirthDate => "\""u8;

    private static ReadOnlySpan<byte> DeceasedOpen => ",\"deceasedDateTime\":\""u8;

    private static ReadOnlySpan<byte> DeceasedClose => "\""u8;

    private static readonly byte[] MaritalStatusOpen = Encoding.UTF8.GetBytes(
        $",\"maritalStatus\":{{\"coding\":[{{\"system\":\"{CodeSystems.V3MaritalStatus}\",\"code\":\"");

    private static ReadOnlySpan<byte> MaritalStatusClose => "\"}]}"u8;

    private static readonly byte[] CommunicationOpen = Encoding.UTF8.GetBytes(
        $",\"communication\":[{{\"language\":{{\"coding\":[{{\"system\":\"{CodeSystems.Bcp47}\",\"code\":\"");

    private static ReadOnlySpan<byte> CommunicationClose => "\"}]}}]"u8;

    private static ReadOnlySpan<byte> ManagingOrganizationOpen => ",\"managingOrganization\":{\"reference\":\"Organization/"u8;

    private static ReadOnlySpan<byte> Tail => "\"}}"u8;

    /// <exception cref="ArgumentException"><see cref="PatientValues.Gender"/> is not an
    /// administrative-gender code, <see cref="PatientValues.BirthSex"/> is set but not a birth sex code, only one of a
    /// race or ethnicity code and display is set, or a string value is empty (absence is null).</exception>
    public void Write(in PatientValues values, IBufferWriter<byte> output)
    {
        ReadOnlySpan<byte> gender = GenderCode(values.Gender);
        ReadOnlySpan<byte> birthSex = values.BirthSex is null ? default : BirthSexCode(values.BirthSex);
        Span<byte> span = output.GetSpan(MaxLength(in values) + gender.Length + birthSex.Length);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);

        if (values.RaceCode is not null || values.EthnicityCode is not null || values.BirthSex is not null)
        {
            Append(ExtensionOpen, span, ref position);
            bool first = true;
            if (values.RaceCode is not null)
            {
                AppendOmbCategory(RaceOpen, values.RaceCode, values.RaceDisplay!, span, ref position);
                first = false;
            }

            if (values.EthnicityCode is not null)
            {
                AppendSeparator(ref first, span, ref position);
                AppendOmbCategory(EthnicityOpen, values.EthnicityCode, values.EthnicityDisplay!, span, ref position);
            }

            if (values.BirthSex is not null)
            {
                AppendSeparator(ref first, span, ref position);
                Append(BirthSexOpen, span, ref position);
                Append(birthSex, span, ref position);
                Append(BirthSexClose, span, ref position);
            }

            Append(ExtensionClose, span, ref position);
        }

        Append(_identifierOpen, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(AfterIdentifierValue, span, ref position);
        AppendString(values.FamilyName, span, ref position);
        Append(AfterFamily, span, ref position);
        Append(gender, span, ref position);
        Append(AfterGender, span, ref position);
        position += IsoInstantWriter.Write(values.BirthDate, TimePrecision.Day, span[position..]);
        Append(AfterBirthDate, span, ref position);

        if (values.DeceasedEpoch is { } deceased)
        {
            Append(DeceasedOpen, span, ref position);
            position += IsoInstantWriter.Write(deceased, TimePrecision.Second, span[position..]);
            Append(DeceasedClose, span, ref position);
        }

        if (values.MaritalStatus is { } maritalStatus)
        {
            AppendCoding(MaritalStatusOpen, maritalStatus, MaritalStatusClose, span, ref position);
        }

        if (values.Language is { } language)
        {
            AppendCoding(CommunicationOpen, language, CommunicationClose, span, ref position);
        }

        Append(ManagingOrganizationOpen, span, ref position);
        AppendString(values.ManagingOrganizationId, span, ref position);
        Append(Tail, span, ref position);

        output.Advance(position);
    }

    private static ReadOnlySpan<byte> GenderCode(string gender, [CallerArgumentExpression(nameof(gender))] string? name = null) => gender switch
    {
        "male" => "male"u8,
        "female" => "female"u8,
        "other" => "other"u8,
        "unknown" => "unknown"u8,
        _ => throw new ArgumentException($"Gender '{gender}' is not an administrative-gender code.", name),
    };

    // The US Core Birth Sex value set: F and M from v3 AdministrativeGender, UNK from v3 NullFlavor.
    private static ReadOnlySpan<byte> BirthSexCode(string birthSex, [CallerArgumentExpression(nameof(birthSex))] string? name = null) => birthSex switch
    {
        "F" => "F"u8,
        "M" => "M"u8,
        "UNK" => "UNK"u8,
        _ => throw new ArgumentException($"Birth sex '{birthSex}' is not a US Core birth sex code (F, M or UNK).", name),
    };

    private static void AppendSeparator(ref bool first, Span<byte> destination, ref int position)
    {
        if (!first)
        {
            Append(ExtensionSeparator, destination, ref position);
        }

        first = false;
    }

    // Mirrors Write branch for branch (gender and birth sex codes aside), so the requested span always covers every byte
    // written.
    private int MaxLength(in PatientValues values)
    {
        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + SlotLength(values.FamilyName)
            + SlotLength(values.ManagingOrganizationId);

        int raceLength = OmbCategoryLength(RaceOpen, values.RaceCode, values.RaceDisplay, "values.RaceCode", "values.RaceDisplay");
        int ethnicityLength = OmbCategoryLength(EthnicityOpen, values.EthnicityCode, values.EthnicityDisplay, "values.EthnicityCode", "values.EthnicityDisplay");
        int birthSexLength = values.BirthSex is null ? 0 : BirthSexOpen.Length + BirthSexClose.Length;
        int extensions = (raceLength > 0 ? 1 : 0) + (ethnicityLength > 0 ? 1 : 0) + (birthSexLength > 0 ? 1 : 0);
        if (extensions > 0)
        {
            length += ExtensionOpen.Length + raceLength + ethnicityLength + birthSexLength + ExtensionClose.Length
                + ((extensions - 1) * ExtensionSeparator.Length);
        }

        if (values.DeceasedEpoch.HasValue)
        {
            length += DeceasedOpen.Length + IsoInstantWriter.SecondLength + DeceasedClose.Length;
        }

        if (values.MaritalStatus is { } maritalStatus)
        {
            length += CodingLength(
                MaritalStatusOpen,
                maritalStatus,
                MaritalStatusClose,
                $"{nameof(values)}.{nameof(values.MaritalStatus)}.{nameof(CodedValue.Code)}",
                $"{nameof(values)}.{nameof(values.MaritalStatus)}.{nameof(CodedValue.Display)}");
        }

        if (values.Language is { } language)
        {
            length += CodingLength(
                CommunicationOpen,
                language,
                CommunicationClose,
                $"{nameof(values)}.{nameof(values.Language)}.{nameof(CodedValue.Code)}",
                $"{nameof(values)}.{nameof(values.Language)}.{nameof(CodedValue.Display)}");
        }

        return length;
    }

    // Zero when the category is absent; the display is written twice (coding display and text).
    private static int OmbCategoryLength(ReadOnlySpan<byte> open, string? code, string? display, string codeName, string displayName)
    {
        if (code is null && display is null)
        {
            return 0;
        }

        if (code is null || display is null)
        {
            throw new ArgumentException(
                $"{codeName} and {displayName} must both be set or both be null.",
                code is null ? codeName : displayName);
        }

        return open.Length + SlotLength(code, codeName) + CodingAfterCode.Length + (2 * SlotLength(display, displayName))
            + OmbAfterDisplay.Length + OmbClose.Length;
    }

    // The names locate a missing code or display in the exception; callers pass constants, so sizing allocates nothing.
    private static int CodingLength(ReadOnlySpan<byte> open, CodedValue coding, ReadOnlySpan<byte> close, string codeName, string displayName) =>
        open.Length + SlotLength(coding.Code, codeName) + CodingAfterCode.Length + SlotLength(coding.Display, displayName) + close.Length;

    private static void AppendCoding(ReadOnlySpan<byte> open, CodedValue coding, ReadOnlySpan<byte> close, Span<byte> destination, ref int position)
    {
        Append(open, destination, ref position);
        AppendString(coding.Code, destination, ref position);
        Append(CodingAfterCode, destination, ref position);
        AppendString(coding.Display, destination, ref position);
        Append(close, destination, ref position);
    }

    private static void AppendOmbCategory(ReadOnlySpan<byte> open, string code, string display, Span<byte> destination, ref int position)
    {
        Append(open, destination, ref position);
        AppendString(code, destination, ref position);
        Append(CodingAfterCode, destination, ref position);
        AppendString(display, destination, ref position);
        Append(OmbAfterDisplay, destination, ref position);
        AppendString(display, destination, ref position);
        Append(OmbClose, destination, ref position);
    }

    // The opening of a US Core race or ethnicity extension through its ombCategory code slot.
    private static byte[] EncodeOmbCategoryOpen(string url) => Encoding.UTF8.GetBytes(
        $"{{\"url\":\"{url}\",\"extension\":[{{\"url\":\"ombCategory\",\"valueCoding\":{{\"system\":\"{CodeSystems.CdcRaceAndEthnicity}\",\"code\":\"");
}
