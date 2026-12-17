// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.FhirFakes.Workflow.Enrichers;
using Ignixa.Serialization.SourceNodes;

namespace Ignixa.FhirFakes.Workflow.Predefined;

/// <summary>
/// Built-in workflow scenario pack: a practitioner's daily appointment schedule, with each
/// appointment linking a Patient, Practitioner, and Encounter through a search-response-ready graph.
/// </summary>
public static class DailyAppointmentScheduleScenario
{
    private static readonly Func<PractitionerState>[] PractitionerRoster =
    [
        PractitionerState.FamilyPractitioner,
        PractitionerState.Internist,
        PractitionerState.Pediatrician,
    ];

    [Scenario(
        Id = "DailyAppointmentSchedule",
        Category = "Schedule",
        Description = "Practitioner day schedule with appointments linking patient, practitioner, and encounter context")]
    public static WorkflowScenarioResult GetDailyAppointmentSchedule(
        IFhirSchemaProvider schemaProvider,
        WorkflowScenarioOptions options,
        [ScenarioParameter(Min = 1, Max = 10, Description = "Number of practitioners on the schedule")] int practitionerCount = 1,
        [ScenarioParameter(Min = 0, Max = 50, Description = "Number of appointments across all practitioners")] int appointmentCount = 12)
    {
        ArgumentNullException.ThrowIfNull(schemaProvider);
        ArgumentNullException.ThrowIfNull(options);

        var seed = options.Seed ?? 0;
        var faker = new SchemaBasedFhirResourceFaker(schemaProvider, seed, options.Clock);
        if (options.Tag is not null)
        {
            faker.WithTag(options.Tag);
        }

        var workflowGraph = new WorkflowGraphBuilder();

        var practitioners = new List<ResourceJsonNode>(practitionerCount);
        for (var i = 0; i < practitionerCount; i++)
        {
            var carrier = new ScenarioContext(new FakeGenerationOptions { Seed = seed, Clock = options.Clock });
            using (carrier.Entropy.Enter(string.Create(CultureInfo.InvariantCulture, $"practitioner-{i}")))
            {
                ScenarioStateRunner.Run([PractitionerRoster[i % PractitionerRoster.Length]()], carrier, faker);
            }

            workflowGraph.AddScenario(carrier);
            practitioners.Add(carrier.CurrentPractitioner!);
        }

        var appointmentSubjects = new List<(ResourceJsonNode Patient, ResourceJsonNode Encounter)>(appointmentCount);
        for (var i = 0; i < appointmentCount; i++)
        {
            // Every appointment shares the run seed and is told apart by its scenario name, which keys its entropy
            // scope: ids hash the full scope path, whereas a per-appointment 32-bit seed could collide.
            var context = new ScenarioBuilder(schemaProvider, new FakeGenerationOptions { Seed = seed, Clock = options.Clock })
                .WithName(string.Create(CultureInfo.InvariantCulture, $"appointment-patient/{i}"))
                .WithTag(options.Tag)
                .WithPatient(_ => { })
                .AddState(EncounterState.Ambulatory("Scheduled visit"))
                .Build();

            workflowGraph.AddScenario(context);
            appointmentSubjects.Add((context.Patient!, context.CurrentEncounter!));
        }

        var scheduleDate = new DateTimeOffset(options.Clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        workflowGraph.WithEnrichers(_ => new AppointmentSchedulingEnricher(practitioners, appointmentSubjects, scheduleDate));

        // Enrichers draw from the shared faker; give them their own stream rather than whatever the states left behind
        faker.Reseed(GenerationEntropy.DeriveSeed(seed, "enrichment"));

        var graph = workflowGraph.Build(new ResourceGraphEnrichmentContext
        {
            SchemaProvider = schemaProvider,
            Faker = faker,
            Clock = options.Clock,
        });

        var resourceCounts = graph.AllResources
            .GroupBy(r => r.ResourceType)
            .ToDictionary(g => g.Key, g => g.Count());

        return new WorkflowScenarioResult
        {
            Graph = graph,
            Manifest = new WorkflowManifest
            {
                ScenarioId = "DailyAppointmentSchedule",
                Seed = seed,
                PrimaryResourceType = "Appointment",
                ResourceCountsByType = resourceCounts,
            },
        };
    }
}
