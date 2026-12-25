// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Bogus;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.Models;
using Ignixa.Serialization.SourceNodes;

namespace Ignixa.FhirFakes.Scenarios;

/// <summary>
/// Holds the state of a scenario during and after generation.
/// Contains the patient, all generated resources, timeline, and attributes.
/// </summary>
/// <remarks>
/// Not thread-safe: draws and ids advance per-purpose counters, so a context must be used by one thread at a time.
/// </remarks>
public sealed class ScenarioContext
{
    private readonly List<ResourceJsonNode> _encounters = [];
    private readonly List<ResourceJsonNode> _conditions = [];
    private readonly List<ResourceJsonNode> _observations = [];
    private readonly List<ResourceJsonNode> _medications = [];
    private readonly List<ResourceJsonNode> _procedures = [];
    private readonly List<ResourceJsonNode> _diagnosticReports = [];
    private readonly List<ResourceJsonNode> _immunizations = [];
    private readonly List<ResourceJsonNode> _allergies = [];
    private readonly List<ResourceJsonNode> _practitioners = [];
    private readonly List<ResourceJsonNode> _organizations = [];
    private readonly List<ResourceJsonNode> _coverages = [];
    private readonly List<ResourceJsonNode> _serviceRequests = [];
    private readonly List<ResourceJsonNode> _goals = [];
    private readonly List<ResourceJsonNode> _carePlans = [];
    private readonly List<ResourceJsonNode> _careTeams = [];
    private readonly List<ResourceJsonNode> _allResources = [];
    private readonly List<ScenarioEvent> _timeline = [];
    private readonly Dictionary<string, object> _attributes = [];
    private readonly Dictionary<string, ResourceJsonNode> _stateResources = [];
    private readonly GenerationEntropy _entropy;
    private ResourceRegistry? _registry;

    /// <summary>
    /// Creates a context with the options of an enclosing <see cref="ScenarioCatalog"/> invocation, else seed 0 and
    /// <see cref="FakeClock.Reference"/>.
    /// </summary>
    public ScenarioContext()
        : this(AmbientGenerationOptions.Capture())
    {
    }

    /// <summary>
    /// Creates a context whose ids, random draws and timestamps are determined by <paramref name="options"/> and, during a
    /// <see cref="ScenarioCatalog"/> invocation, the scenario's id.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The clock's current instant is less than one year after
    /// <see cref="DateTime.MinValue"/>, so the default <see cref="CurrentTime"/> (one year earlier) cannot be
    /// represented.</exception>
    public ScenarioContext(FakeGenerationOptions options)
        : this(options, AmbientGenerationOptions.CurrentScope)
    {
    }

    /// <summary>
    /// Creates a context keyed under <paramref name="invocationScope"/>, for callers that captured the enclosing
    /// invocation earlier; <see langword="null"/> keys it by the options alone.
    /// </summary>
    internal ScenarioContext(FakeGenerationOptions options, string? invocationScope)
    {
        ArgumentNullException.ThrowIfNull(options);
        _entropy = new GenerationEntropy(options, invocationScope);
        CurrentTime = Now.AddYears(-1);
    }

    private ScenarioContext(AmbientGenerationOptions.Ambient? ambient)
        : this(ambient?.Options ?? FakeGenerationOptions.Default, ambient?.ScopeSegment)
    {
    }

    /// <summary>
    /// Gets the run seed.
    /// </summary>
    public int Seed => _entropy.Seed;

    /// <summary>
    /// Gets the clock behind generated timestamps.
    /// </summary>
    public TimeProvider Clock => _entropy.Clock;

    /// <summary>
    /// Gets the current instant of <see cref="Clock"/> in UTC. Unlike <see cref="CurrentTime"/>, it does not advance
    /// with the simulation.
    /// </summary>
    public DateTime Now => Clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Gets the keyed entropy for this run; <see cref="ScenarioStateRunner"/> scopes it to each executing state.
    /// </summary>
    internal GenerationEntropy Entropy => _entropy;

    /// <summary>
    /// Creates a randomizer for <paramref name="purpose"/> within the executing state. Each call returns a new
    /// stream keyed by (seed, state, purpose, call count), so draws are reproducible and independent of other states.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="purpose"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="purpose"/> is empty.</exception>
    public Randomizer CreateRandomizer(string purpose) => new(_entropy.NextSeed(purpose));

    /// <summary>
    /// Creates a Bogus <see cref="Faker"/> for <paramref name="purpose"/> within the executing state, keyed like
    /// <see cref="CreateRandomizer"/>, whose relative date helpers and <see cref="Faker.Person"/> are anchored to
    /// <see cref="Clock"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="purpose"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="purpose"/> is empty.</exception>
    public Faker CreateFaker(string purpose) => GenerationEntropy.CreateFaker(_entropy.NextSeed(purpose), Clock);

    /// <summary>
    /// Returns a new id for a <paramref name="resourceType"/> resource created by the executing state. Ids are
    /// UUID version 8 text derived from (seed, state, resource type, call count).
    /// </summary>
    /// <remarks>
    /// Only a <see cref="ScenarioBuilder"/> or another generator marks a state as executing. When
    /// <see cref="States.ScenarioState.Execute"/> is called directly, ids derive from (seed, resource type, call count), so
    /// the first resource of a type gets the same id in every context with the same seed. Give each such context its own
    /// seed when their resources are combined. <see cref="CreateRandomizer"/> and <see cref="CreateFaker"/> repeat likewise.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="resourceType"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="resourceType"/> is empty.</exception>
    public string NewId(string resourceType) => _entropy.NextId(resourceType);

    /// <summary>
    /// Gets or sets the scenario name.
    /// </summary>
    public string ScenarioName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the scenario description.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the patient resource.
    /// </summary>
    public ResourceJsonNode? Patient { get; set; }

    /// <summary>
    /// Gets or sets the current simulation time.
    /// Used for temporal sequencing of resources. Defaults to one year before <see cref="Now"/>.
    /// </summary>
    public DateTime CurrentTime { get; set; }

    /// <summary>
    /// Gets or sets the patient's birth date.
    /// Used for age calculations.
    /// </summary>
    public DateTime BirthDate { get; set; }

    /// <summary>
    /// Gets the current encounter context (most recent encounter).
    /// Resources like Observations and Conditions can reference this.
    /// </summary>
    public ResourceJsonNode? CurrentEncounter { get; private set; }

    /// <summary>
    /// Gets all encounter resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Encounters => _encounters;

    /// <summary>
    /// Gets all condition resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Conditions => _conditions;

    /// <summary>
    /// Gets all observation resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Observations => _observations;

    /// <summary>
    /// Gets all medication request resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Medications => _medications;

    /// <summary>
    /// Gets all procedure resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Procedures => _procedures;

    /// <summary>
    /// Gets all diagnostic report resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> DiagnosticReports => _diagnosticReports;

    /// <summary>
    /// Gets all immunization resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Immunizations => _immunizations;

    /// <summary>
    /// Gets all allergy intolerance resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Allergies => _allergies;

    /// <summary>
    /// Gets all practitioner resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Practitioners => _practitioners;

    /// <summary>
    /// Gets the current practitioner context (most recently added practitioner).
    /// Resources like Encounters, Procedures, and MedicationRequests can reference this.
    /// </summary>
    public ResourceJsonNode? CurrentPractitioner { get; private set; }

    /// <summary>
    /// Gets all organization resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Organizations => _organizations;

    /// <summary>
    /// Gets the current organization context (most recently added organization).
    /// Resources like Encounters, Practitioners, and Coverage can reference this.
    /// </summary>
    public ResourceJsonNode? CurrentOrganization { get; private set; }

    /// <summary>
    /// Gets all coverage resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Coverages => _coverages;

    /// <summary>
    /// Gets the current coverage context (most recent coverage).
    /// </summary>
    public ResourceJsonNode? CurrentCoverage { get; private set; }

    /// <summary>
    /// Gets all service request resources generated in this scenario.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> ServiceRequests => _serviceRequests;

    /// <summary>
    /// Gets the current service request context (most recent service request).
    /// Resources like Tasks and DiagnosticReports can reference this.
    /// </summary>
    public ResourceJsonNode? CurrentServiceRequest { get; private set; }

    /// <summary>
    /// Gets all goal resources generated in this scenario.
    /// Goals define desired health outcomes that care plans aim to achieve.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> Goals => _goals;

    /// <summary>
    /// Gets the current goal context (most recently added goal).
    /// CarePlans can reference goals for care coordination.
    /// </summary>
    public ResourceJsonNode? CurrentGoal { get; private set; }

    /// <summary>
    /// Gets all care plan resources generated in this scenario.
    /// CarePlans define activities and interventions to achieve goals.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> CarePlans => _carePlans;

    /// <summary>
    /// Gets the current care plan context (most recently added care plan).
    /// </summary>
    public ResourceJsonNode? CurrentCarePlan { get; private set; }

    /// <summary>
    /// Gets all care team resources generated in this scenario.
    /// CareTeams coordinate care across multiple practitioners for a patient.
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> CareTeams => _careTeams;

    /// <summary>
    /// Gets the current care team context (most recently added care team).
    /// </summary>
    public ResourceJsonNode? CurrentCareTeam { get; private set; }

    /// <summary>
    /// Gets all resources generated in this scenario (in generation order).
    /// </summary>
    public IReadOnlyList<ResourceJsonNode> AllResources => _allResources;

    /// <summary>
    /// Gets the timeline of events in chronological order.
    /// </summary>
    public IReadOnlyList<ScenarioEvent> Timeline => _timeline;

    /// <summary>
    /// Gets the scenario attributes (key-value store for custom state).
    /// Examples: "diabetes_severity", "blood_pressure_controlled", etc.
    /// </summary>
    public IReadOnlyDictionary<string, object> Attributes => _attributes;

    /// <summary>
    /// Gets the current age of the patient in years.
    /// Uses calendar-correct arithmetic (AddYears) instead of fractional days.
    /// </summary>
    public int CurrentAge => AgeHelper.AgeAsOf(BirthDate, CurrentTime);

    /// <summary>
    /// Sets the resource registry for automatic resource tracking.
    /// Called internally by ScenarioBuilder during Build().
    /// </summary>
    internal void SetRegistry(ResourceRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    /// <summary>
    /// Registers a resource with optional logical name in the registry.
    /// </summary>
    private void RegisterResource(ResourceJsonNode resource, string? logicalName = null)
    {
        if (_registry is not null)
        {
            var identity = new ResourceIdentity(resource.ResourceType, resource.Id, logicalName);
            _registry.Register(identity);
        }
    }

    /// <summary>
    /// Adds the patient resource to the AllResources collection.
    /// Called internally by PatientBuilderState to ensure Patient is included in AllResources.
    /// </summary>
    internal void AddPatient(ResourceJsonNode patient)
    {
        ArgumentNullException.ThrowIfNull(patient);
        _allResources.Add(patient);
        RegisterResource(patient, "patient");
    }

    /// <summary>
    /// Adds an encounter resource to the scenario.
    /// </summary>
    public void AddEncounter(ResourceJsonNode encounter, string description)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        _encounters.Add(encounter);
        _allResources.Add(encounter);
        CurrentEncounter = encounter;
        RegisterResource(encounter, "current-encounter");
        AddTimelineEvent("Encounter", encounter.Id, "Encounter", description);
    }

    /// <summary>
    /// Adds a condition resource to the scenario.
    /// </summary>
    public void AddCondition(ResourceJsonNode condition, string description)
    {
        ArgumentNullException.ThrowIfNull(condition);
        _conditions.Add(condition);
        _allResources.Add(condition);
        RegisterResource(condition);
        AddTimelineEvent("ConditionOnset", condition.Id, "Condition", description);
    }

    /// <summary>
    /// Records a condition end event in the timeline.
    /// Used by ConditionEndState when a condition is resolved/ended.
    /// </summary>
    /// <param name="conditionId">The condition resource ID.</param>
    /// <param name="description">Description of the end event.</param>
    public void RecordConditionEnd(string conditionId, string description)
    {
        ArgumentNullException.ThrowIfNull(conditionId);
        AddTimelineEvent("ConditionEnd", conditionId, "Condition", description);
    }

    /// <summary>
    /// Adds an observation resource to the scenario.
    /// </summary>
    public void AddObservation(ResourceJsonNode observation, string description)
    {
        ArgumentNullException.ThrowIfNull(observation);
        _observations.Add(observation);
        _allResources.Add(observation);
        RegisterResource(observation);
        AddTimelineEvent("Observation", observation.Id, "Observation", description);
    }

    /// <summary>
    /// Adds a medication request resource to the scenario.
    /// </summary>
    public void AddMedication(ResourceJsonNode medication, string description)
    {
        ArgumentNullException.ThrowIfNull(medication);
        _medications.Add(medication);
        _allResources.Add(medication);
        RegisterResource(medication);
        AddTimelineEvent("MedicationOrder", medication.Id, "MedicationRequest", description);
    }

    /// <summary>
    /// Adds a procedure resource to the scenario.
    /// </summary>
    public void AddProcedure(ResourceJsonNode procedure, string description)
    {
        ArgumentNullException.ThrowIfNull(procedure);
        _procedures.Add(procedure);
        _allResources.Add(procedure);
        RegisterResource(procedure);
        AddTimelineEvent("Procedure", procedure.Id, "Procedure", description);
    }

    /// <summary>
    /// Adds a diagnostic report resource to the scenario.
    /// </summary>
    public void AddDiagnosticReport(ResourceJsonNode diagnosticReport, string description)
    {
        ArgumentNullException.ThrowIfNull(diagnosticReport);
        _diagnosticReports.Add(diagnosticReport);
        _allResources.Add(diagnosticReport);
        RegisterResource(diagnosticReport);
        AddTimelineEvent("DiagnosticReport", diagnosticReport.Id, "DiagnosticReport", description);
    }

    /// <summary>
    /// Adds an immunization resource to the scenario.
    /// </summary>
    public void AddImmunization(ResourceJsonNode immunization, string description)
    {
        ArgumentNullException.ThrowIfNull(immunization);
        _immunizations.Add(immunization);
        _allResources.Add(immunization);
        RegisterResource(immunization);
        AddTimelineEvent("Immunization", immunization.Id, "Immunization", description);
    }

    /// <summary>
    /// Adds an allergy intolerance resource to the scenario.
    /// </summary>
    public void AddAllergy(ResourceJsonNode allergy, string description)
    {
        ArgumentNullException.ThrowIfNull(allergy);
        _allergies.Add(allergy);
        _allResources.Add(allergy);
        RegisterResource(allergy);
        AddTimelineEvent("AllergyIntolerance", allergy.Id, "AllergyIntolerance", description);
    }

    /// <summary>
    /// Adds a practitioner resource to the scenario.
    /// </summary>
    /// <param name="practitioner">The practitioner resource to add.</param>
    /// <param name="specialty">The practitioner's specialty description for timeline event.</param>
    public void AddPractitioner(ResourceJsonNode practitioner, string specialty)
    {
        ArgumentNullException.ThrowIfNull(practitioner);
        _practitioners.Add(practitioner);
        _allResources.Add(practitioner);
        RegisterResource(practitioner);
        AddTimelineEvent("Practitioner", practitioner.Id, "Practitioner", specialty);
    }

    /// <summary>
    /// Sets the current practitioner context.
    /// Subsequent resources (Encounters, Procedures, etc.) can reference this practitioner.
    /// </summary>
    /// <param name="practitioner">The practitioner to set as current.</param>
    public void SetCurrentPractitioner(ResourceJsonNode practitioner)
    {
        ArgumentNullException.ThrowIfNull(practitioner);
        CurrentPractitioner = practitioner;
        RegisterResource(practitioner, "current-practitioner");
    }

    /// <summary>
    /// Adds an organization resource to the scenario.
    /// </summary>
    /// <param name="organization">The organization resource to add.</param>
    /// <param name="name">The organization's name for timeline event.</param>
    /// <param name="setAsCurrent">If true, sets this organization as the current context.</param>
    public void AddOrganization(ResourceJsonNode organization, string name, bool setAsCurrent = true)
    {
        ArgumentNullException.ThrowIfNull(organization);
        _organizations.Add(organization);
        _allResources.Add(organization);
        if (setAsCurrent)
        {
            CurrentOrganization = organization;
            RegisterResource(organization, "current-organization");
        }
        else
        {
            RegisterResource(organization);
        }
        AddTimelineEvent("Organization", organization.Id, "Organization", name);
    }

    /// <summary>
    /// Sets the current organization context.
    /// Subsequent resources (Encounters, Practitioners, Coverage, etc.) can reference this organization.
    /// </summary>
    /// <param name="organization">The organization to set as current.</param>
    public void SetCurrentOrganization(ResourceJsonNode organization)
    {
        ArgumentNullException.ThrowIfNull(organization);
        CurrentOrganization = organization;
        RegisterResource(organization, "current-organization");
    }

    /// <summary>
    /// Adds a coverage resource to the scenario.
    /// </summary>
    public void AddCoverage(ResourceJsonNode coverage, string description)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        _coverages.Add(coverage);
        _allResources.Add(coverage);
        CurrentCoverage = coverage;
        RegisterResource(coverage, "current-coverage");
        AddTimelineEvent("Coverage", coverage.Id, "Coverage", description);
    }

    /// <summary>
    /// Adds a service request resource to the scenario.
    /// </summary>
    /// <param name="serviceRequest">The service request resource to add.</param>
    /// <param name="description">Description for the timeline event (typically the service name).</param>
    public void AddServiceRequest(ResourceJsonNode serviceRequest, string description)
    {
        ArgumentNullException.ThrowIfNull(serviceRequest);
        _serviceRequests.Add(serviceRequest);
        _allResources.Add(serviceRequest);
        CurrentServiceRequest = serviceRequest;
        RegisterResource(serviceRequest, "current-service-request");
        AddTimelineEvent("ServiceRequest", serviceRequest.Id, "ServiceRequest", description);
    }

    /// <summary>
    /// Adds a goal resource to the scenario.
    /// Goals define desired health outcomes that care plans and interventions aim to achieve.
    /// </summary>
    /// <param name="goal">The goal resource to add.</param>
    /// <param name="description">Description for the timeline event (typically the goal description).</param>
    public void AddGoal(ResourceJsonNode goal, string description)
    {
        ArgumentNullException.ThrowIfNull(goal);
        _goals.Add(goal);
        _allResources.Add(goal);
        CurrentGoal = goal;
        RegisterResource(goal, "current-goal");
        AddTimelineEvent("Goal", goal.Id, "Goal", description);
    }

    /// <summary>
    /// Adds a care plan resource to the scenario.
    /// CarePlans define activities and interventions to achieve goals and coordinate care.
    /// </summary>
    /// <param name="carePlan">The care plan resource to add.</param>
    /// <param name="title">Title for the timeline event (the care plan title).</param>
    public void AddCarePlan(ResourceJsonNode carePlan, string title)
    {
        ArgumentNullException.ThrowIfNull(carePlan);
        _carePlans.Add(carePlan);
        _allResources.Add(carePlan);
        CurrentCarePlan = carePlan;
        RegisterResource(carePlan, "current-care-plan");
        AddTimelineEvent("CarePlan", carePlan.Id, "CarePlan", title);
    }

    /// <summary>
    /// Adds a care team resource to the scenario.
    /// CareTeams coordinate care across multiple practitioners for a patient.
    /// </summary>
    /// <param name="careTeam">The care team resource to add.</param>
    /// <param name="description">Description for the timeline event (the team name).</param>
    public void AddCareTeam(ResourceJsonNode careTeam, string description)
    {
        ArgumentNullException.ThrowIfNull(careTeam);
        _careTeams.Add(careTeam);
        _allResources.Add(careTeam);
        CurrentCareTeam = careTeam;
        RegisterResource(careTeam, "current-care-team");
        AddTimelineEvent("CareTeam", careTeam.Id, "CareTeam", description);
    }

    /// <summary>
    /// Sets an attribute value.
    /// </summary>
    public void SetAttribute(string name, object value)
    {
        ArgumentNullException.ThrowIfNull(name);
        _attributes[name] = value;
    }

    /// <summary>
    /// Gets an attribute value, returning default if not found.
    /// </summary>
    public T GetAttribute<T>(string name, T defaultValue = default!)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_attributes.TryGetValue(name, out var value) && value is T typedValue)
        {
            return typedValue;
        }
        return defaultValue;
    }

    /// <summary>
    /// Checks if an attribute exists.
    /// </summary>
    public bool HasAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _attributes.ContainsKey(name);
    }

    /// <summary>
    /// Advances the current simulation time by the specified duration.
    /// </summary>
    public void AdvanceTime(TimeSpan duration)
    {
        CurrentTime = CurrentTime.Add(duration);
    }

    /// <summary>
    /// Adds an event to the timeline.
    /// </summary>
    private void AddTimelineEvent(string eventType, string resourceId, string resourceType, string description)
    {
        _timeline.Add(new ScenarioEvent(CurrentTime, eventType, resourceId, resourceType, description));
    }

    /// <summary>
    /// Creates a transaction Bundle containing all resources from this scenario.
    /// Resources are added in generation order (Patient first, then others).
    /// Each entry uses urn:uuid references for client-assigned IDs.
    /// </summary>
    /// <returns>A Bundle representing a FHIR transaction bundle.</returns>
    public Bundle ToBundle() => ResourceBundleComposer.ToTransactionBundle(_allResources);

    /// <summary>
    /// Creates a batch Bundle containing all resources from this scenario.
    /// Resources are added in generation order (Patient first, then others).
    /// Each entry uses resolved references (ResourceType/id format).
    /// Suitable for scenarios where resources are already created on the server.
    /// </summary>
    /// <returns>A Bundle representing a FHIR batch bundle.</returns>
    public Bundle ToBatchBundle() => ResourceBundleComposer.ToBatchBundle(_allResources);

    /// <summary>
    /// Alias for ToBundle(). Creates a transaction bundle with urn:uuid references.
    /// </summary>
    /// <returns>A Bundle representing a FHIR transaction bundle.</returns>
    public Bundle ToTransactionBundle() => ToBundle();

    /// <summary>
    /// Registers a resource created by a state with the given StateId.
    /// Enables cross-state references via GetStateResource().
    /// </summary>
    /// <param name="stateId">The StateId from the state that created this resource.</param>
    /// <param name="resource">The resource to register.</param>
    internal void RegisterStateResource(string? stateId, ResourceJsonNode resource)
    {
        if (!string.IsNullOrEmpty(stateId))
        {
            _stateResources[stateId] = resource;
        }
    }

    /// <summary>
    /// Gets a resource created by a state with the given StateId.
    /// Returns null if no resource with this StateId exists.
    /// </summary>
    /// <param name="stateId">The StateId to look up.</param>
    /// <returns>The resource, or null if not found.</returns>
    public ResourceJsonNode? GetStateResource(string stateId)
    {
        ArgumentException.ThrowIfNullOrEmpty(stateId);
        return _stateResources.TryGetValue(stateId, out var resource) ? resource : null;
    }

    /// <summary>
    /// Rewrites all references in the scenario resources to the specified format.
    /// This is useful when the scenario was built with one reference format but needs to be
    /// output in a different format (e.g., for transaction vs batch bundles).
    /// </summary>
    /// <param name="metadataProvider">Provider for reference field metadata.</param>
    /// <param name="targetFormat">Target reference format.</param>
    /// <remarks>
    /// If no registry exists (e.g., lifecycle generator scenarios), builds one on-demand
    /// from all resources in the context.
    /// </remarks>
    public void RewriteReferences(IReferenceMetadataProvider metadataProvider, ReferenceFormat targetFormat)
    {
        ArgumentNullException.ThrowIfNull(metadataProvider);

        // Build registry on-demand if it doesn't exist (lifecycle generator case)
        IReadOnlyDictionary<string, ResourceIdentity> identities;
        if (_registry != null)
        {
            identities = _registry.All;
        }
        else
        {
            // No registry set up - build identity map from resources
            var map = new Dictionary<string, ResourceIdentity>();
            foreach (var resource in _allResources)
            {
                // Skip resources without valid IDs - they cannot be referenced
                if (string.IsNullOrEmpty(resource.Id))
                {
                    continue;
                }

                var identity = new ResourceIdentity(resource.ResourceType, resource.Id, null);

                // Use TryAdd to avoid overwriting duplicate IDs
                map.TryAdd(resource.Id, identity);
            }
            identities = map;
        }

        var rewriter = new ReferenceRewriterService(metadataProvider);
        rewriter.RewriteReferences(_allResources, identities, targetFormat);
    }
}
