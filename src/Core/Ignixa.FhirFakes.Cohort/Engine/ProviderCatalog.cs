// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// The explicit, ordered list of providers the engine runs for every patient. The order is fixed:
/// demographics, encounters, diagnoses, medications, labs, microbiology, charting.
/// </summary>
internal static class ProviderCatalog
{
    /// <summary>
    /// Builds the default providers for <paramref name="model"/>, constructing every shape, emitter and
    /// distribution once. The providers are immutable and safe to share across threads.
    /// </summary>
    /// <exception cref="ModelValidationException">The model lacks a canonical the emitters require, or holds more
    /// organisms than the microbiology draw layout supports.</exception>
    public static IReadOnlyList<ICohortProvider> CreateDefault(EffectiveModel model) => CreateDefault(model, []);

    /// <summary>
    /// Builds the default providers for <paramref name="model"/> as <see cref="CreateDefault(EffectiveModel)"/> does, with
    /// <paramref name="episodes"/> (from overlays) forced on every patient they generate: the diagnoses provider records each
    /// episode's condition and the labs provider applies its lab trajectories. Without episodes the providers are those of
    /// <see cref="CreateDefault(EffectiveModel)"/>.
    /// </summary>
    /// <exception cref="ModelValidationException">As <see cref="CreateDefault(EffectiveModel)"/>.</exception>
    public static IReadOnlyList<ICohortProvider> CreateDefault(EffectiveModel model, IReadOnlyList<Episode> episodes)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(episodes);
        CohortModel cohort = model.Model;
        CohortShapes shapes = CohortShapes.FromCanonicals(cohort.Canonicals);

        return
        [
            new DemographicsProvider(new PatientEmitter(shapes.Patient), cohort.Topology.PatientsPerFacility),
            new EncountersProvider(new EncounterEmitter(shapes.Encounter), shapes, cohort),
            new DiagnosesProvider(shapes, cohort, episodes),
            new MedicationsProvider(shapes, cohort),
            new LabsProvider(new LabSpecimenEmitter(shapes.Lab), new LabObservationEmitter(shapes.Lab, shapes.LocalCodeSystem), cohort, episodes),
            new MicrobiologyProvider(shapes, cohort),
            new ChartingProvider(shapes, cohort),
        ];
    }

    /// <summary>
    /// Builds the facility-scoped reference provider for <paramref name="model"/>, which runs once per facility rather
    /// than per patient. Immutable and safe to share across threads.
    /// </summary>
    /// <exception cref="ModelValidationException">The model lacks a canonical the emitters require.</exception>
    public static ReferenceProvider CreateReference(EffectiveModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        CohortModel cohort = model.Model;
        ReferenceShape shape = CohortShapes.FromCanonicals(cohort.Canonicals).Reference;
        return new ReferenceProvider(new OrganizationEmitter(shape), new LocationEmitter(shape), new MedicationEmitter(shape), cohort);
    }
}
