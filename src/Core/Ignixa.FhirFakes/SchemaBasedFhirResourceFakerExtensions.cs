// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Models;
using Ignixa.Serialization.SourceNodes;

namespace Ignixa.FhirFakes;

/// <summary>
/// Extension methods for <see cref="SchemaBasedFhirResourceFaker"/> providing convenient
/// resource creation shortcuts.
/// </summary>
public static class SchemaBasedFhirResourceFakerExtensions
{
    /// <summary>
    /// Creates a fake Patient resource.
    /// </summary>
    public static ResourceJsonNode CreatePatient(this SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(faker);
        return faker.Generate("Patient");
    }

    /// <summary>
    /// Creates a fake Observation resource.
    /// </summary>
    public static ResourceJsonNode CreateObservation(this SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(faker);
        return faker.Generate("Observation");
    }

    /// <summary>
    /// Creates a fake Condition resource.
    /// </summary>
    public static ResourceJsonNode CreateCondition(this SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(faker);
        return faker.Generate("Condition");
    }

    /// <summary>
    /// Creates a fake Encounter resource.
    /// </summary>
    public static ResourceJsonNode CreateEncounter(this SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(faker);
        return faker.Generate("Encounter");
    }

    /// <summary>
    /// Creates a fake MedicationRequest resource.
    /// </summary>
    public static ResourceJsonNode CreateMedicationRequest(this SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(faker);
        return faker.Generate("MedicationRequest");
    }

    /// <summary>
    /// Creates a transaction bundle containing a patient compartment with related resources.
    /// </summary>
    /// <remarks>
    /// Entries are POST requests with client-assigned <c>urn:uuid:{id}</c> fullUrls. Every Encounter,
    /// Condition, and Observation <c>subject.reference</c> is the patient entry's <c>urn:uuid:{id}</c>
    /// fullUrl, so a transaction processor resolves it to the server-assigned patient.
    /// </remarks>
    /// <param name="faker">The faker instance.</param>
    /// <param name="observationCount">Number of observations to create (default: 2).</param>
    /// <param name="conditionCount">Number of conditions to create (default: 1).</param>
    /// <param name="encounterCount">Number of encounters to create (default: 1).</param>
    /// <returns>A Bundle containing all the resources.</returns>
    public static Bundle CreatePatientCompartmentBundle(
        this SchemaBasedFhirResourceFaker faker,
        int observationCount = 2,
        int conditionCount = 1,
        int encounterCount = 1)
    {
        ArgumentNullException.ThrowIfNull(faker);

        var patient = faker.CreatePatient();
        var subject = $"urn:uuid:{patient.Id}";
        var resources = new List<ResourceJsonNode> { patient };
        AddSubjectResources(resources, encounterCount, faker.CreateEncounter, subject);
        AddSubjectResources(resources, conditionCount, faker.CreateCondition, subject);
        AddSubjectResources(resources, observationCount, faker.CreateObservation, subject);

        return ResourceBundleComposer.ToTransactionBundle(resources);
    }

    private static void AddSubjectResources(List<ResourceJsonNode> resources, int count, Func<ResourceJsonNode> create, string subject)
    {
        for (int i = 0; i < count; i++)
        {
            var resource = create();
            resource.MutableNode["subject"] = new JsonObject
            {
                ["reference"] = subject
            };
            resources.Add(resource);
        }
    }
}
