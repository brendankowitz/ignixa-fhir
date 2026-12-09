// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Builders.Profiles;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification;

namespace Ignixa.FhirFakes.Scenarios.States;

/// <summary>
/// Initial state that creates the Patient resource using PatientBuilder.
/// This is typically the first state in any scenario and provides access to
/// sophisticated demographics through the PatientBuilder fluent API.
/// </summary>
public sealed class PatientBuilderState : ScenarioState
{
    private readonly Func<PatientBuilder, PatientBuilder> _configure;
    private readonly Func<IFhirSchemaProvider, PatientBuilder> _builderFactory;

    /// <summary>
    /// Gets or sets the starting simulation date. Defaults to one year before the generation clock.
    /// </summary>
    public DateTime? StartDate { get; init; }

    /// <summary>
    /// Creates a new PatientBuilderState with the specified configuration.
    /// </summary>
    /// <param name="configure">Configuration for the PatientBuilder; it must configure the given builder in place and
    /// return it.</param>
    /// <param name="builderFactory">Factory function to create the PatientBuilder instance. Builders it constructs
    /// without a seed are seeded from the scenario, so they are reproducible; it must construct the builder it returns
    /// (or return one already seeded with <see cref="PatientBuilder.WithSeed"/>).</param>
    public PatientBuilderState(
        Func<PatientBuilder, PatientBuilder> configure,
        Func<IFhirSchemaProvider, PatientBuilder> builderFactory)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(builderFactory);

        _configure = configure;
        _builderFactory = builderFactory;
        Name = "PatientBuilder";
    }

    /// <summary>
    /// Creates the Patient resource using PatientBuilder and initializes the scenario context.
    /// </summary>
    /// <exception cref="InvalidOperationException">The builder factory returned an unseeded builder constructed outside it,
    /// or the configure function returned a different builder than it was given.</exception>
    public override void Execute(ScenarioContext context, SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(faker);

        // Builders the factory constructs are seeded from this state's keyed stream at construction, so demographics the
        // factory already samples (for example FromSeattle) are reproducible. An unseeded builder was constructed outside
        // the factory call and may already hold unseeded draws, which seeding now could not undo.
        PatientBuilder builder;
        using (PendingPatientSeed.Use(() => context.Entropy.NextSeed("patient")))
        {
            builder = _builderFactory(faker.SchemaProvider);
        }

        if (!builder.IsSeeded)
        {
            throw new InvalidOperationException(
                "The PatientBuilderState builder factory returned an unseeded PatientBuilder, so it was constructed outside the " +
                "factory and anything it sampled is not reproducible. Construct the builder inside the factory, or call WithSeed " +
                "on it before sampling anything.");
        }

        // The id comes from the scenario's keyed id stream unless the factory set one (configuration may also set its own):
        // deriving it from the builder's 32-bit seed would let two different scenarios under one run seed share a patient
        // id. It is always drawn, so the id stream stays in step either way.
        string patientId = context.NewId("Patient");
        builder.WithClock(context.Clock);
        if (!builder.HasId)
        {
            builder.WithId(patientId);
        }

        if (!ReferenceEquals(_configure(builder), builder))
        {
            throw new InvalidOperationException(
                "The PatientBuilderState configure function returned a different PatientBuilder than the one it was given. " +
                "Configure the given builder in place and return it: a new builder would lose the scenario's seed, clock and patient id.");
        }

        // Apply the scenario's tag to the patient if set
        if (faker.Tag != null)
        {
            builder.WithTag(faker.Tag);
        }

        // Build the patient resource
        var patient = builder.Build();

        // Determine start date (default to one year before the generation clock)
        var startDate = StartDate ?? context.Now.AddYears(-1);

        // Calculate birth date from patient's configured age
        var age = builder.Age ?? 30; // Default age if not configured
        var birthDate = startDate.AddYears(-age);

        // Initialize context
        context.Patient = patient;
        context.BirthDate = birthDate;
        context.CurrentTime = startDate;

        // Add patient to AllResources collection so it's included in scenario.AllResources
        context.AddPatient(patient);

        // Store demographics as attributes for later use
        if (builder.Gender != null)
        {
            context.SetAttribute("gender", builder.Gender);
        }

        context.SetAttribute("age", age);

        if (builder.ProfileAttributes.TryGetValue(USCorePatientProfile.UsCoreRaceAttribute, out var ethnicity) && ethnicity is string ethnicityString)
        {
            context.SetAttribute("ethnicity", ethnicityString);
        }

        if (builder.ZipCode != null)
        {
            context.SetAttribute("zipCode", builder.ZipCode);
        }

        if (builder.BMI.HasValue)
        {
            context.SetAttribute("bmi", builder.BMI.Value);
        }
    }
}
