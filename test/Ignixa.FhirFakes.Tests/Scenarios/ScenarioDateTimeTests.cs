// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes.Tests.Scenarios;

/// <summary>
/// A FHIR dateTime with a time needs a time zone, so a caller's <see cref="DateTime"/> without a kind is written as UTC.
/// </summary>
public partial class ScenarioDateTimeTests
{
    [Fact]
    public void GivenDatesWithoutAKind_WhenBuilt_ThenEveryDateTimeIsWrittenAsUtc()
    {
        // Arrange
        var start = new DateTime(2024, 3, 5, 8, 30, 0, DateTimeKind.Unspecified);

        // Act
        ScenarioContext context = new ScenarioBuilder(new R4CoreSchemaProvider())
            .WithPatient(age: 40, startDate: start)
            .AddEncounter("Visit")
            .AddPeanutAllergy()
            .AddComprehensiveMetabolicPanel()
            .AddObservation(FhirCode.Observations.BloodGlucose, 80m, 140m, "mg/dL")
            .AddConditionOnset(FhirCode.Conditions.Asthma, assignToAttribute: "asthma")
            .EndCondition("asthma")
            .AddMedicationOrder(FhirCode.Medications.Lisinopril10mg)
            .AddImmunization(new ImmunizationState { Code = Immunizations.Influenza })
            .AddProcedure(new ProcedureState { Code = Procedures.Appendectomy, Note = "Note" })
            .AddCarePlan(new CarePlanState { Title = "Plan", Description = "Plan", Note = "Note" })
            .AddServiceRequest(new ServiceRequestState { Code = ServiceRequestCodes.Laboratory.CBCWithDifferential, AuthoredOn = start, OccurrenceDateTime = start, Note = "Note" })
            .Build();

        // Assert
        string[] dateTimes = [.. context.AllResources.SelectMany(resource => DateTimeText().Matches(resource.MutableNode().ToJsonString())).Select(match => match.Groups[1].Value)];
        dateTimes.ShouldAllBe(text => text.EndsWith('Z'));
        context.CurrentEncounter!.MutableNode()["period"]!["start"]!.GetValue<string>().ShouldBe("2024-03-05T08:30:00.0000000Z");
        context.ServiceRequests[0].MutableNode()["occurrenceDateTime"]!.GetValue<string>().ShouldBe("2024-03-05T08:30:00.0000000Z");
    }

    [GeneratedRegex("\"([0-9]{4}-[0-9]{2}-[0-9]{2}T[^\"]*)\"")]
    private static partial Regex DateTimeText();
}
