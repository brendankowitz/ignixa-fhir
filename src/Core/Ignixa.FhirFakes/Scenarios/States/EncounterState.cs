// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Scenarios.Codes;

namespace Ignixa.FhirFakes.Scenarios.States;

/// <summary>
/// State that creates an Encounter resource.
/// Encounters represent clinical visits and provide context for other resources.
/// </summary>
public sealed class EncounterState : ScenarioState, ICodedScenarioState
{
    /// <summary>
    /// Gets or sets the encounter type code.
    /// </summary>
    public FhirCode EncounterType { get; init; } = FhirCode.EncounterTypes.Ambulatory;

    FhirCode ICodedScenarioState.Code => EncounterType;

    /// <summary>
    /// Gets or sets the encounter status.
    /// Cross-version compatible values: "planned", "in-progress", "cancelled", "entered-in-error", "unknown".
    /// Note: "finished" (STU3-R4B) was renamed to "completed" in R5. Use "in-progress" for cross-version compatibility.
    /// </summary>
    public string Status { get; init; } = "in-progress";

    /// <summary>
    /// Gets or sets the encounter class ("AMB", "EMER", "IMP", etc.).
    /// </summary>
    public string EncounterClass { get; init; } = "AMB";

    /// <summary>
    /// Gets or sets the reason for the encounter (human-readable description).
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>
    /// Gets or sets the encounter duration in minutes.
    /// </summary>
    public int DurationMinutes { get; init; } = 30;

    /// <summary>
    /// Creates an Encounter resource linked to the patient.
    /// </summary>
    public override void Execute(ScenarioContext context, SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(faker);

        if (context.Patient is null)
        {
            throw new InvalidOperationException("Cannot create Encounter without a Patient. Ensure InitialState runs first.");
        }

        var encounter = faker.Generate("Encounter");
        var node = encounter.MutableNode;

        // Set required fields
        node["id"] = context.NewId("Encounter");

        // R5 renamed several encounter-status codes (e.g. "finished" -> "completed").
        // Map the pre-R5 codes to their R5+ equivalents so the status validates in every version.
        node["status"] = MapStatusForVersion(Status, faker.SchemaProvider.Version);

        // Set class. R4/R4B/STU3: a single Coding (0..1). R5: 0..* CodeableConcept, so it
        // must be a JSON array of CodeableConcept.
        var classCoding = new JsonObject
        {
            ["system"] = FhirCode.Systems.EncounterType,
            ["code"] = EncounterClass,
            ["display"] = EncounterType.Display
        };
        node["class"] = faker.SchemaProvider.IsR5OrLater()
            ? new JsonArray { new JsonObject { ["coding"] = new JsonArray { classCoding } } }
            : classCoding;

        // Set type
        node["type"] = new JsonArray
        {
            new JsonObject
            {
                ["coding"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["system"] = EncounterType.System,
                        ["code"] = EncounterType.Code,
                        ["display"] = EncounterType.Display
                    }
                },
                ["text"] = EncounterType.Display
            }
        };

        // Set patient reference
        node["subject"] = new JsonObject
        {
            ["reference"] = $"Patient/{context.Patient.Id}"
        };

        // Set period (R5 uses "actualPeriod" instead of "period")
        var startTime = context.CurrentTime;
        var endTime = startTime.AddMinutes(DurationMinutes);
        var periodField = VersionFieldOverrides.GetFieldName(
            faker.SchemaProvider.Version,
            "Encounter",
            "period");
        node[periodField] = new JsonObject
        {
            ["start"] = startTime.ToString("o"),
            ["end"] = endTime.ToString("o")
        };

        // Set reason if provided (version-aware field name: R4/R4B uses "reasonCode", STU3 uses "reason", R5 uses backbone element)
        if (!string.IsNullOrEmpty(Reason))
        {
            var reasonField = VersionFieldOverrides.GetFieldName(
                faker.SchemaProvider.Version,
                "Encounter",
                "reasonCode");

            // Skip R5 as it requires a different structure (Encounter.Reason backbone element)
            if (!string.IsNullOrEmpty(reasonField))
            {
                node[reasonField] = new JsonArray
                {
                    new JsonObject
                    {
                        ["text"] = Reason
                    }
                };
            }
        }

        // Set participant if practitioner is available.
        // R5 renamed Encounter.participant.individual to Encounter.participant.actor.
        if (context.CurrentPractitioner is not null)
        {
            var actorField = faker.SchemaProvider.IsR5OrLater()
                ? "actor"
                : "individual";

            node["participant"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["coding"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["system"] = "http://terminology.hl7.org/CodeSystem/v3-ParticipationType",
                                    ["code"] = "PPRF",
                                    ["display"] = "Primary Performer"
                                }
                            }
                        }
                    },
                    [actorField] = new JsonObject
                    {
                        ["reference"] = $"Practitioner/{context.CurrentPractitioner.Id}"
                    }
                }
            };
        }

        // Set serviceProvider if organization is available
        if (context.CurrentOrganization is not null)
        {
            node["serviceProvider"] = new JsonObject
            {
                ["reference"] = $"Organization/{context.CurrentOrganization.Id}"
            };
        }

        // Add to context
        var description = Reason ?? EncounterType.Display;
        context.AddEncounter(encounter, description);

        // NEW: Register with StateId for cross-references
        context.RegisterStateResource(StateId, encounter);
    }

    /// <summary>
    /// Maps a pre-R5 encounter-status code to its R5+ equivalent. Codes shared across versions
    /// (planned, in-progress, cancelled, entered-in-error, unknown) pass through unchanged.
    /// </summary>
    private static string MapStatusForVersion(string status, Ignixa.Abstractions.FhirVersion version)
    {
        if (version < Ignixa.Abstractions.FhirVersion.R5)
        {
            return status;
        }

        return status switch
        {
            "finished" => "completed",
            "arrived" or "triaged" => "in-progress",
            "onleave" => "on-hold",
            _ => status
        };
    }

    /// <summary>
    /// Creates an ambulatory encounter state.
    /// </summary>
    public static EncounterState Ambulatory(string? reason = null) => new()
    {
        EncounterType = FhirCode.EncounterTypes.Ambulatory,
        EncounterClass = "AMB",
        Reason = reason
    };

    /// <summary>
    /// Creates an emergency encounter state.
    /// </summary>
    public static EncounterState Emergency(string? reason = null) => new()
    {
        EncounterType = FhirCode.EncounterTypes.Emergency,
        EncounterClass = "EMER",
        Reason = reason
    };

    /// <summary>
    /// Creates an inpatient encounter state.
    /// </summary>
    public static EncounterState Inpatient(string? reason = null, int durationMinutes = 1440) => new()
    {
        EncounterType = FhirCode.EncounterTypes.Inpatient,
        EncounterClass = "IMP",
        Reason = reason,
        DurationMinutes = durationMinutes
    };

    /// <summary>
    /// Creates a wellness visit encounter state.
    /// </summary>
    public static EncounterState Wellness(string? reason = null) => new()
    {
        EncounterType = FhirCode.EncounterTypes.Wellness,
        EncounterClass = "AMB",
        Reason = reason ?? "Routine wellness visit"
    };
}
