// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Emit;

public class DosageTemplateTests
{
    private const string Route = "\"route\":{\"coding\":[{\"system\":\"http://snomed.info/sct\",\"code\":\"26643006\"}]}";
    private const string TimingCode = "\"code\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-GTSAbbreviation\",\"code\":\"Q6H\"}]}";
    private const string Dose = "{\"value\":1000,\"unit\":\"mg\",\"system\":\"http://unitsofmeasure.org\",\"code\":\"mg\"}";
    private const string MaxDose = "\"maxDosePerPeriod\":{\"numerator\":{\"value\":4},\"denominator\":{\"value\":1,\"unit\":\"d\",\"system\":\"http://unitsofmeasure.org\"}}";
    private const string Method = "\"method\":{\"coding\":[{\"system\":\"http://snomed.info/sct\",\"code\":\"421521009\"}]}";

    private static readonly DosageTemplate Oral = new(1000, "mg", "26643006", "421521009", "Q6H", dosesPerDay: 4, infusionMinutes: null, rate: null, rateUnit: null);

    private static readonly DosageTemplate Infusion = new(0.5, "g", "47625008", "422145002", "Q8H", dosesPerDay: 3, infusionMinutes: 30, rate: 1.25, rateUnit: "g/h");

    [Fact]
    public void GivenEveryRequestPart_WhenWritten_ThenTextTimingRouteDoseAndMaxDoseInR4Order() =>
        Text(Oral.RequestInstruction(RequestDosageParts.TimingCode | RequestDosageParts.Dose | RequestDosageParts.MaxDose)).ShouldBe(
            "{\"text\":\"1000 mg Q6H\",\"timing\":{" + TimingCode + "}," + Route + ",\"doseAndRate\":[{\"doseQuantity\":" + Dose + "}]," + MaxDose + "}");

    [Fact]
    public void GivenNoOptionalRequestPart_WhenWritten_ThenTextAndRouteOnly() =>
        Text(Oral.RequestInstruction(RequestDosageParts.None)).ShouldBe("{\"text\":\"1000 mg Q6H\"," + Route + "}");

    [Fact]
    public void GivenAnInfusion_WhenRequestWrittenWithoutTimingCode_ThenTimingRepeatCarriesItsDuration() =>
        Text(Infusion.RequestInstruction(RequestDosageParts.None)).ShouldBe(
            "{\"text\":\"0.5 g Q8H\",\"timing\":{\"repeat\":{\"duration\":30,\"durationUnit\":\"min\"}}," +
            "\"route\":{\"coding\":[{\"system\":\"http://snomed.info/sct\",\"code\":\"47625008\"}]}}");

    [Theory]
    [InlineData(false, "{\"timing\":{" + TimingCode + "}," + Route + "}")]
    [InlineData(true, "{\"timing\":{" + TimingCode + "}," + Route + "," + MaxDose + "}")]
    public void GivenADispense_WhenWritten_ThenTimingCodeAndRouteWithOptionalMaxDose(bool maxDose, string expected) =>
        Text(Oral.DispenseInstruction(maxDose)).ShouldBe(expected);

    [Fact]
    public void GivenAnAdministration_WhenWritten_ThenTextMethodAndDose() =>
        Text(Oral.AdministrationDosage).ShouldBe("{\"text\":\"1000 mg\"," + Method + ",\"dose\":" + Dose + "}");

    [Fact]
    public void GivenAnIcuSingleDose_WhenWritten_ThenMethodAndDoseWithoutRate()
    {
        // Act / Assert
        Oral.HasRate.ShouldBeFalse();
        Text(Oral.IcuAdministrationDosage).ShouldBe("{" + Method + ",\"dose\":" + Dose + "}");
    }

    [Fact]
    public void GivenAnIcuInfusion_WhenWritten_ThenMethodDoseAndRate()
    {
        // Act / Assert
        Infusion.HasRate.ShouldBeTrue();
        Text(Infusion.IcuAdministrationDosage).ShouldBe(
            "{\"method\":{\"coding\":[{\"system\":\"http://snomed.info/sct\",\"code\":\"422145002\"}]}," +
            "\"dose\":{\"value\":0.5,\"unit\":\"g\",\"system\":\"http://unitsofmeasure.org\",\"code\":\"g\"}," +
            "\"rateQuantity\":{\"value\":1.25,\"unit\":\"g/h\",\"system\":\"http://unitsofmeasure.org\",\"code\":\"g/h\"}}");
    }

    [Fact]
    public void GivenAnotherDose_WhenAnIcuDosageIsAppended_ThenOnlyTheDosesNumberDiffers()
    {
        // Arrange
        var destination = new byte[Infusion.IcuAdministrationDosageMaxLength];
        int position = 0;

        // Act
        Infusion.AppendIcuAdministrationDosage(new ScaledDecimal(125, 3), destination, ref position);

        // Assert
        Text(destination.AsSpan(0, position)).ShouldBe(Text(Infusion.IcuAdministrationDosage).Replace("\"value\":0.5,", "\"value\":0.125,", StringComparison.Ordinal));
    }

    [Fact]
    public void GivenEveryFragment_WhenParsed_ThenEachIsOneJsonObject()
    {
        // Arrange
        List<byte[]> fragments = [Infusion.AdministrationDosage.ToArray(), Infusion.IcuAdministrationDosage.ToArray(), Infusion.DispenseInstruction(true).ToArray()];
        for (int parts = 0; parts < 8; parts++)
        {
            fragments.Add(Infusion.RequestInstruction((RequestDosageParts)parts).ToArray());
            fragments.Add(Oral.RequestInstruction((RequestDosageParts)parts).ToArray());
        }

        // Act / Assert
        foreach (byte[] fragment in fragments)
        {
            using JsonDocument document = JsonDocument.Parse(fragment);
            document.RootElement.ValueKind.ShouldBe(JsonValueKind.Object);
        }
    }

    [Theory]
    [InlineData("", "26643006", "421521009", "Q6H")]
    [InlineData("mg", "", "421521009", "Q6H")]
    [InlineData("mg", "26643006", "", "Q6H")]
    [InlineData("mg", "26643006", "421521009", "")]
    public void GivenAnEmptyField_WhenConstructed_ThenThrows(string unit, string route, string method, string frequency) =>
        Should.Throw<ArgumentException>(() => new DosageTemplate(1, unit, route, method, frequency, 1, infusionMinutes: null, rate: null, rateUnit: null));

    private static string Text(ReadOnlySpan<byte> fragment) => Encoding.UTF8.GetString(fragment);
}
