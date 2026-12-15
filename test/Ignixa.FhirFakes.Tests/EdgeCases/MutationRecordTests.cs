// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.EdgeCases;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.EdgeCases;

public class MutationRecordTests
{
    [Fact]
    public void GivenTwoRecordsWithEqualPositionalMembers_WhenCompared_ThenEqualWithEqualHashes()
    {
        // Arrange
        var first = new MutationRecord("data-quality.unitVariant", "Observation.valueQuantity.unit", "mmol/L", "mmol/l", "Unit written as a variant spelling.");
        var second = new MutationRecord("data-quality.unitVariant", "Observation.valueQuantity.unit", "mmol/L", "mmol/l", "Unit written as a variant spelling.");

        // Act / Assert
        first.ShouldBe(second);
        first.GetHashCode().ShouldBe(second.GetHashCode());
        (first with { After = "MMOL/L" }).ShouldNotBe(second);
    }

    [Theory]
    [InlineData("data-quality.unitVariant", FaultKind.UnitVariant)]
    [InlineData("data-quality.missingUnit", FaultKind.MissingUnit)]
    [InlineData("data-quality.sentinelValue", FaultKind.SentinelValue)]
    [InlineData("data-quality.floatNoise", FaultKind.FloatNoise)]
    [InlineData("data-quality.reducedDatePrecision", FaultKind.ReducedDatePrecision)]
    [InlineData("data-quality.trailingWhitespace", FaultKind.TrailingWhitespace)]
    [InlineData("data-quality.placeholderText", FaultKind.PlaceholderText)]
    [InlineData("data-quality.freeTextCode", FaultKind.FreeTextCode)]
    [InlineData("data-quality.codeSystemFallback", FaultKind.CodeSystemFallback)]
    [InlineData("data-quality.correctedStatus", FaultKind.CorrectedStatus)]
    public void GivenDataQualityCategory_WhenFaultRead_ThenItIsTheCategorysFault(string category, FaultKind fault) =>
        new MutationRecord(category, "Observation.status", "final", "corrected", "x").Fault.ShouldBe(fault);

    [Theory]
    [InlineData("unicode.rtl")]
    [InlineData("temporal.leapYear")]
    [InlineData("data-quality.exactDuplicate")]
    [InlineData("data-quality.UnitVariant")]
    [InlineData("data-quality.")]
    [InlineData("")]
    public void GivenEdgeCaseOrUnknownCategory_WhenFaultRead_ThenNull(string category) =>
        new MutationRecord(category, "Patient.name[0].family", "Smith", "x", "x").Fault.ShouldBeNull();

    [Fact]
    public void GivenRecordCopiedWithAnotherCategory_WhenFaultRead_ThenFollowsTheCategory()
    {
        // Arrange
        var record = new MutationRecord("data-quality.unitVariant", "Observation.valueQuantity.unit", "mmol/L", "mmol/l", "x");

        // Act
        MutationRecord copy = record with { Category = "unicode.rtl" };

        // Assert
        record.Fault.ShouldBe(FaultKind.UnitVariant);
        copy.Fault.ShouldBeNull();
    }

    [Fact]
    public void GivenDataQualityRecord_WhenSerializedDirectly_ThenFaultIsNotAProperty()
    {
        // Arrange
        var record = new MutationRecord("data-quality.correctedStatus", "Observation.status", "final", "corrected", "x");

        // Act
        string json = JsonSerializer.Serialize(record);

        // Assert
        json.ShouldBe("""{"Category":"data-quality.correctedStatus","Path":"Observation.status","Before":"final","After":"corrected","Description":"x"}""");
    }
}
