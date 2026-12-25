// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Globalization;
using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;
using Ignixa.FhirFakes.Terminology;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The precompiled UTF-8 JSON of one formulary entry's FHIR R4 <c>Dosage</c> in every form the medication kinds write,
/// each a complete object: an order's instruction (<see cref="RequestInstruction"/>), a dispense's
/// (<see cref="DispenseInstruction"/>), a ward administration's dosage (<see cref="AdministrationDosage"/>) and an ICU
/// administration's (<see cref="IcuAdministrationDosage"/>). Routes and methods are SNOMED CT, the frequency an HL7 v3
/// GTSAbbreviation code, doses and rates UCUM quantities, and the maximum dose that many administrations per day. Built
/// once per entry and immutable after construction, so one instance is thread-safe.
/// </summary>
internal sealed class DosageTemplate
{
    private const string Snomed = CodeSystems.SnomedCt;
    private const string FrequencySystem = "http://terminology.hl7.org/CodeSystem/v3-GTSAbbreviation";

    private static readonly byte[] MaxDoseDenominator = Encoding.UTF8.GetBytes(
        $"}},\"denominator\":{{\"value\":1,\"unit\":\"d\",\"system\":\"{CodeSystems.Ucum}\"}}}}");

    private static readonly byte[] QuantitySystemOpen = Encoding.UTF8.GetBytes($"\",\"system\":\"{CodeSystems.Ucum}\",\"code\":\"");

    private readonly byte[][] _requestInstructions;
    private readonly byte[][] _dispenseInstructions;
    private readonly byte[] _administrationDosage;
    private readonly byte[] _icuAdministrationDosage;

    // The ICU dosage around its dose's number, for a dose other than the entry's.
    private readonly byte[] _icuBeforeDose;
    private readonly byte[] _icuAfterDose;

    /// <param name="dose">The amount per administration in <paramref name="unit"/>, finite and above 0.</param>
    /// <param name="unit">The UCUM code of the dose.</param>
    /// <param name="route">The SNOMED CT route concept id.</param>
    /// <param name="method">The SNOMED CT administration method concept id.</param>
    /// <param name="frequency">The GTSAbbreviation frequency code.</param>
    /// <param name="dosesPerDay">The administrations a day <paramref name="frequency"/> means, at least 1.</param>
    /// <param name="infusionMinutes">The minutes each dose is infused over, or null.</param>
    /// <param name="rate">The infusion rate in <paramref name="rateUnit"/>, or null for single doses.</param>
    /// <param name="rateUnit">The UCUM code of the rate; set exactly when <paramref name="rate"/> is.</param>
    /// <exception cref="ArgumentException">A string is empty, or the rate and its unit are not set together.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A dose, rate, count or duration is not positive and finite.</exception>
    public DosageTemplate(double dose, string unit, string route, string method, string frequency, int dosesPerDay, int? infusionMinutes, double? rate, string? rateUnit)
    {
        Positive(dose, nameof(dose));
        ArgumentOutOfRangeException.ThrowIfLessThan(dosesPerDay, 1);
        if (infusionMinutes is { } minutes)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(minutes, 1, nameof(infusionMinutes));
        }

        if (rate.HasValue != rateUnit is not null)
        {
            throw new ArgumentException("A rate and its unit are set together.", nameof(rateUnit));
        }

        string doseText = Number(dose);
        byte[] text = Segment(output => Property(output, "text", $"{doseText} {unit} {frequency}"));
        byte[] administrationText = Segment(output => Property(output, "text", $"{doseText} {unit}"));
        byte[] repeat = infusionMinutes is { } duration
            ? Segment(output =>
            {
                output.Write("\"repeat\":{\"duration\":"u8);
                Raw(output, duration.ToString(CultureInfo.InvariantCulture));
                output.Write(",\"durationUnit\":\"min\"}"u8);
            })
            : [];
        byte[] timingCode = Segment(output => Concept(output, "code", FrequencySystem, frequency));
        byte[] routeConcept = Segment(output => Concept(output, "route", Snomed, route));
        byte[] methodConcept = Segment(output => Concept(output, "method", Snomed, method));
        byte[] doseQuantity = Segment(output => Quantity(output, doseText, unit));
        byte[] doseAndRate = Segment(output =>
        {
            output.Write("\"doseAndRate\":[{\"doseQuantity\":"u8);
            output.Write(doseQuantity);
            output.Write("}]"u8);
        });
        byte[] maxDose = Segment(output =>
        {
            output.Write("\"maxDosePerPeriod\":{\"numerator\":{\"value\":"u8);
            Raw(output, dosesPerDay.ToString(CultureInfo.InvariantCulture));
            output.Write(MaxDoseDenominator);
        });
        byte[] dosePart = Segment(output =>
        {
            output.Write("\"dose\":"u8);
            output.Write(doseQuantity);
        });
        byte[] ratePart = rate is { } value
            ? Segment(output =>
            {
                output.Write("\"rateQuantity\":"u8);
                Quantity(output, Number(Positive(value, nameof(rate))), rateUnit!);
            })
            : [];

        HasRate = rate.HasValue;
        _requestInstructions = new byte[8][];
        for (int parts = 0; parts < _requestInstructions.Length; parts++)
        {
            var include = (RequestDosageParts)parts;
            byte[] timing = Timing(repeat, include.HasFlag(RequestDosageParts.TimingCode) ? timingCode : []);
            _requestInstructions[parts] = Dosage(
                text,
                timing,
                routeConcept,
                include.HasFlag(RequestDosageParts.Dose) ? doseAndRate : [],
                include.HasFlag(RequestDosageParts.MaxDose) ? maxDose : []);
        }

        byte[] dispenseTiming = Timing(repeat, timingCode);
        _dispenseInstructions = [Dosage(dispenseTiming, routeConcept), Dosage(dispenseTiming, routeConcept, maxDose)];
        _administrationDosage = Dosage(administrationText, methodConcept, dosePart);
        _icuBeforeDose = Segment(output =>
        {
            output.Write("{"u8);
            output.Write(methodConcept);
            output.Write(",\"dose\":{\"value\":"u8);
        });
        _icuAfterDose = Segment(output =>
        {
            QuantityUnit(output, unit);
            if (ratePart.Length > 0)
            {
                output.Write(","u8);
                output.Write(ratePart);
            }

            output.Write("}"u8);
        });
        _icuAdministrationDosage = [.. _icuBeforeDose, .. Encoding.ASCII.GetBytes(doseText), .. _icuAfterDose];
    }

    /// <summary>Whether the entry is infused at a rate, which <see cref="IcuAdministrationDosage"/> then carries.</summary>
    public bool HasRate { get; }

    /// <summary>A ward administration's dosage: <c>{text, method, dose}</c>.</summary>
    public ReadOnlySpan<byte> AdministrationDosage => _administrationDosage;

    /// <summary>An ICU administration's dosage: <c>{method, dose, rateQuantity}</c>, the rate only when <see cref="HasRate"/>.</summary>
    public ReadOnlySpan<byte> IcuAdministrationDosage => _icuAdministrationDosage;

    /// <summary>The most bytes <see cref="AppendIcuAdministrationDosage"/> writes.</summary>
    public int IcuAdministrationDosageMaxLength => _icuBeforeDose.Length + ScaledDecimal.MaxFormattedLength + _icuAfterDose.Length;

    /// <summary>Appends <see cref="IcuAdministrationDosage"/> with <paramref name="dose"/>, in the entry's unit, in place of its dose.</summary>
    public void AppendIcuAdministrationDosage(ScaledDecimal dose, Span<byte> destination, ref int position)
    {
        Append(_icuBeforeDose, destination, ref position);
        position += dose.Format(destination[position..]);
        Append(_icuAfterDose, destination, ref position);
    }

    /// <summary>
    /// An order's dosage instruction: <c>{text, timing{repeat{duration, durationUnit}, code}, route, doseAndRate,
    /// maxDosePerPeriod}</c>, with the timing's code, the dose and the maximum dose as <paramref name="parts"/> says and its
    /// repeat for an infused entry; a timing with neither is left out.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="parts"/> names an undefined part.</exception>
    public ReadOnlySpan<byte> RequestInstruction(RequestDosageParts parts)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)parts, (uint)_requestInstructions.Length, nameof(parts));
        return _requestInstructions[(int)parts];
    }

    /// <summary>A dispense's dosage instruction: <c>{timing{repeat, code}, route, maxDosePerPeriod}</c>, the maximum dose when <paramref name="maxDose"/>.</summary>
    public ReadOnlySpan<byte> DispenseInstruction(bool maxDose) => _dispenseInstructions[maxDose ? 1 : 0];

    private static double Positive(double value, string name)
    {
        if (!(double.IsFinite(value) && value > 0))
        {
            throw new ArgumentOutOfRangeException(name, value, "Must be finite and above 0.");
        }

        return value;
    }

    // The shortest text that round-trips the double: a plain integer or decimal for every authored dose ("1000", "0.5").
    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static byte[] Segment(Action<ArrayBufferWriter<byte>> write)
    {
        var output = new ArrayBufferWriter<byte>();
        write(output);
        return output.WrittenSpan.ToArray();
    }

    // A JSON object of the non-empty members, comma-separated.
    private static byte[] Dosage(params byte[][] members) => Segment(output =>
    {
        output.Write("{"u8);
        Join(output, members);
        output.Write("}"u8);
    });

    private static byte[] Timing(byte[] repeat, byte[] code) => repeat.Length == 0 && code.Length == 0
        ? []
        : Segment(output =>
        {
            output.Write("\"timing\":{"u8);
            Join(output, repeat, code);
            output.Write("}"u8);
        });

    private static void Join(ArrayBufferWriter<byte> output, params byte[][] members)
    {
        bool first = true;
        foreach (byte[] member in members.Where(member => member.Length > 0))
        {
            if (!first)
            {
                output.Write(","u8);
            }

            output.Write(member);
            first = false;
        }
    }

    private static void Property(ArrayBufferWriter<byte> output, string name, string value)
    {
        output.Write("\""u8);
        Raw(output, name);
        output.Write("\":\""u8);
        AppendEscaped(output, value);
        output.Write("\""u8);
    }

    private static void Concept(ArrayBufferWriter<byte> output, string name, string system, string code)
    {
        output.Write("\""u8);
        Raw(output, name);
        output.Write("\":{\"coding\":[{\"system\":\""u8);
        AppendEscaped(output, system);
        output.Write("\",\"code\":\""u8);
        AppendEscaped(output, code);
        output.Write("\"}]}"u8);
    }

    private static void Quantity(ArrayBufferWriter<byte> output, string value, string unit)
    {
        output.Write("{\"value\":"u8);
        Raw(output, value);
        QuantityUnit(output, unit);
    }

    // The rest of a quantity after its value, to its closing brace.
    private static void QuantityUnit(ArrayBufferWriter<byte> output, string unit)
    {
        output.Write(",\"unit\":\""u8);
        AppendEscaped(output, unit);
        output.Write(QuantitySystemOpen);
        AppendEscaped(output, unit);
        output.Write("\"}"u8);
    }

    // ASCII known not to need escaping: names and invariant-culture numbers.
    private static void Raw(ArrayBufferWriter<byte> output, string ascii) =>
        output.Advance(Encoding.ASCII.GetBytes(ascii, output.GetSpan(ascii.Length)));
}
