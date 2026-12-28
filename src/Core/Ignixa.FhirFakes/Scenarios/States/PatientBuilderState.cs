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
    /// <param name="configure">Configuration for the PatientBuilder. It usually configures the given builder in place and
    /// returns it, but it may return a replacement builder.</param>
    /// <param name="builderFactory">Factory function that creates the PatientBuilder instance.</param>
    /// <remarks>
    /// Whichever builder either callback returns receives the scenario clock and, unless it already has them, a seed and the
    /// scenario's patient id. Builders constructed inside either callback are seeded at construction, each with its own
    /// seed, so everything they sample is reproducible and relatives built there get ids of their own. A builder
    /// constructed elsewhere is seeded only when it is returned, so draws it made before then are not reproducible.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> or <paramref name="builderFactory"/> is
    /// <see langword="null"/>.</exception>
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
    /// <remarks>
    /// Builders the factory or the configure function construct are seeded from this state's keyed stream at construction,
    /// so everything they sample is reproducible. A builder constructed elsewhere and returned unseeded is seeded here,
    /// so draws it made before it was returned are not reproducible.
    /// </remarks>
    public override void Execute(ScenarioContext context, SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(faker);

        // The id comes from the scenario's keyed id stream unless a builder already has one: deriving it from the builder's
        // 32-bit seed would let two different scenarios under one run seed share a patient id.
        string patientId = context.NewId("Patient");

        // The pending-seed scope spans both callbacks, so a builder the configure function constructs is seeded at
        // construction, before it samples anything.
        PatientBuilder builder;
        using (PendingPatientSeed.Use(NextSeed))
        {
            builder = Prepare(_builderFactory(faker.SchemaProvider));

            // A configure function that returns another builder gets the same clock and id.
            PatientBuilder configured = _configure(builder);
            builder = ReferenceEquals(configured, builder) ? builder : Prepare(configured);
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

        int NextSeed() => context.Entropy.NextSeed("patient");

        PatientBuilder Prepare(PatientBuilder returned)
        {
            if (!returned.IsSeeded)
            {
                returned.WithSeed(NextSeed());
            }

            returned.WithClock(context.Clock);
            if (!returned.HasId)
            {
                returned.WithId(patientId);
            }

            return returned;
        }
    }
}
