// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Item catalogs, each keyed by code (compounds by name).
/// </summary>
public sealed record ItemsSection
{
    // The measured catalogs in document order, declared before MeasuredCatalogKinds, which static initialization reads it for.
    private static readonly (string Name, ResourceKind Kind, Func<ItemsSection, IReadOnlyDictionary<string, ItemSpec>> Of)[] Measured =
    [
        ("lab", ResourceKind.LabObservation, items => items.Lab),
        ("chart", ResourceKind.IcuChartObservation, items => items.Chart),
        ("output", ResourceKind.IcuOutputObservation, items => items.Output),
        ("edTriage", ResourceKind.EdObservation, items => items.EdTriage),
        ("edVitalSigns", ResourceKind.EdVitalSignsObservation, items => items.EdVitalSigns),
    ];
    private readonly IReadOnlyDictionary<string, ItemSpec> _lab = ModelCollections.EmptyMap<ItemSpec>();
    private readonly IReadOnlyDictionary<string, ItemSpec> _chart = ModelCollections.EmptyMap<ItemSpec>();
    private readonly IReadOnlyDictionary<string, DrugSpec> _drug = ModelCollections.EmptyMap<DrugSpec>();
    private readonly IReadOnlyDictionary<string, CompoundSpec> _compound = ModelCollections.EmptyMap<CompoundSpec>();
    private readonly IReadOnlyDictionary<string, CodedItemSpec> _diagnosis = ModelCollections.EmptyMap<CodedItemSpec>();
    private readonly IReadOnlyDictionary<string, CodedItemSpec> _procedure = ModelCollections.EmptyMap<CodedItemSpec>();
    private readonly IReadOnlyDictionary<string, CodedItemSpec> _edProcedure = ModelCollections.EmptyMap<CodedItemSpec>();
    private readonly IReadOnlyDictionary<string, CodedItemSpec> _icuProcedure = ModelCollections.EmptyMap<CodedItemSpec>();
    private readonly IReadOnlyDictionary<string, CodedItemSpec> _homeMedication = ModelCollections.EmptyMap<CodedItemSpec>();
    private readonly IReadOnlyDictionary<string, MicroTestSpec> _microTest = ModelCollections.EmptyMap<MicroTestSpec>();
    private readonly IReadOnlyDictionary<string, CodedItemSpec> _organism = ModelCollections.EmptyMap<CodedItemSpec>();
    private readonly IReadOnlyDictionary<string, AntibioticSpec> _antibiotic = ModelCollections.EmptyMap<AntibioticSpec>();
    private readonly IReadOnlyDictionary<string, ItemSpec> _output = ModelCollections.EmptyMap<ItemSpec>();
    private readonly IReadOnlyDictionary<string, CodedItemSpec> _datetimeEvent = ModelCollections.EmptyMap<CodedItemSpec>();
    private readonly IReadOnlyDictionary<string, ItemSpec> _edTriage = ModelCollections.EmptyMap<ItemSpec>();
    private readonly IReadOnlyDictionary<string, ItemSpec> _edVitalSigns = ModelCollections.EmptyMap<ItemSpec>();

    /// <summary>Lab results keyed by code, LOINC unless an item names its own system.</summary>
    public IReadOnlyDictionary<string, ItemSpec> Lab { get => _lab; init => _lab = ModelCollections.SortedMap(value); }

    /// <summary>ICU chart items keyed by code, LOINC unless an item names its own system.</summary>
    public IReadOnlyDictionary<string, ItemSpec> Chart { get => _chart; init => _chart = ModelCollections.SortedMap(value); }

    /// <summary>The formulary keyed by code, an RxNorm concept id (ASCII digits) unless a drug names its own system.</summary>
    public IReadOnlyDictionary<string, DrugSpec> Drug { get => _drug; init => _drug = ModelCollections.SortedMap(value); }

    /// <summary>Compound medications keyed by name; their ingredients are <see cref="Drug"/> codes.</summary>
    public IReadOnlyDictionary<string, CompoundSpec> Compound { get => _compound; init => _compound = ModelCollections.SortedMap(value); }

    /// <summary>Diagnoses for hospital and ED conditions keyed by code, ICD-10-CM (with its dot, e.g. <c>A41.9</c>) unless an item names its own system.</summary>
    public IReadOnlyDictionary<string, CodedItemSpec> Diagnosis { get => _diagnosis; init => _diagnosis = ModelCollections.SortedMap(value); }

    /// <summary>Hospital procedures keyed by code, ICD-10-PCS unless an item names its own system.</summary>
    public IReadOnlyDictionary<string, CodedItemSpec> Procedure { get => _procedure; init => _procedure = ModelCollections.SortedMap(value); }

    /// <summary>ED procedures keyed by code, a SNOMED CT concept id unless an item names its own system.</summary>
    public IReadOnlyDictionary<string, CodedItemSpec> EdProcedure { get => _edProcedure; init => _edProcedure = ModelCollections.SortedMap(value); }

    /// <summary>ICU procedure events keyed by code, a SNOMED CT concept id unless an item names its own system.</summary>
    public IReadOnlyDictionary<string, CodedItemSpec> IcuProcedure { get => _icuProcedure; init => _icuProcedure = ModelCollections.SortedMap(value); }

    /// <summary>
    /// Medications patients report taking at home, keyed by code (an RxNorm concept id unless an item names its own system), for ED medication statements. Coded
    /// directly rather than through the facility formulary, since home medicines are not dispensed by the facility.
    /// </summary>
    public IReadOnlyDictionary<string, CodedItemSpec> HomeMedication { get => _homeMedication; init => _homeMedication = ModelCollections.SortedMap(value); }

    /// <summary>Microbiology culture tests keyed by code, LOINC unless a test names its own system; each runs on one specimen type.</summary>
    public IReadOnlyDictionary<string, MicroTestSpec> MicroTest { get => _microTest; init => _microTest = ModelCollections.SortedMap(value); }

    /// <summary>Organisms a culture can grow, keyed by code, a SNOMED CT concept id unless an item names its own system.</summary>
    public IReadOnlyDictionary<string, CodedItemSpec> Organism { get => _organism; init => _organism = ModelCollections.SortedMap(value); }

    /// <summary>The antibiotics a grown organism is tested against, keyed by code, a LOINC susceptibility code unless an item names its own system.</summary>
    public IReadOnlyDictionary<string, AntibioticSpec> Antibiotic { get => _antibiotic; init => _antibiotic = ModelCollections.SortedMap(value); }

    /// <summary>ICU fluid outputs keyed by code (LOINC unless an item names its own system), valued in their unit (mL for volumes).</summary>
    public IReadOnlyDictionary<string, ItemSpec> Output { get => _output; init => _output = ModelCollections.SortedMap(value); }

    /// <summary>ICU datetime events keyed by code (a SNOMED CT concept id unless an item names its own system): procedures whose time is charted, such as a line insertion.</summary>
    public IReadOnlyDictionary<string, CodedItemSpec> DatetimeEvent { get => _datetimeEvent; init => _datetimeEvent = ModelCollections.SortedMap(value); }

    /// <summary>ED triage assessments keyed by code (LOINC unless an item names its own system), such as the acuity and pain scores.</summary>
    public IReadOnlyDictionary<string, ItemSpec> EdTriage { get => _edTriage; init => _edTriage = ModelCollections.SortedMap(value); }

    /// <summary>ED vital signs keyed by code (LOINC unless an item names its own system); independent of <see cref="Chart"/>, so ED and ICU values differ.</summary>
    public IReadOnlyDictionary<string, ItemSpec> EdVitalSigns { get => _edVitalSigns; init => _edVitalSigns = ModelCollections.SortedMap(value); }

    /// <summary>
    /// Every measured catalog's JSON name and the kind whose results it values, in document order: what
    /// <see cref="MeasuredCatalogs"/> lists without a model, for the learner.
    /// </summary>
    internal static IReadOnlyList<(string Name, ResourceKind Kind)> MeasuredCatalogKinds { get; } = [.. Measured.Select(catalog => (catalog.Name, catalog.Kind))];

    /// <summary>
    /// Every measured catalog with its JSON name and the kind whose results it values, in document order, so validation
    /// never skips one.
    /// </summary>
    internal IReadOnlyList<(string Name, IReadOnlyDictionary<string, ItemSpec> Catalog, ResourceKind Kind)> MeasuredCatalogs() =>
        [.. Measured.Select(catalog => (catalog.Name, catalog.Of(this), catalog.Kind))];

    /// <summary>Every coded catalog with its JSON name, in document order, so validation never skips one.</summary>
    internal IReadOnlyList<(string Name, IReadOnlyDictionary<string, CodedItemSpec> Catalog)> CodedCatalogs() =>
    [
        ("diagnosis", Diagnosis),
        ("procedure", Procedure),
        ("edProcedure", EdProcedure),
        ("icuProcedure", IcuProcedure),
        ("homeMedication", HomeMedication),
        ("organism", Organism),
        ("datetimeEvent", DatetimeEvent),
    ];

    /// <summary>
    /// Every catalog keyed by code (all but <see cref="Compound"/>) with its JSON name and each code's
    /// <c>system</c> (null for the catalog's standard system), so validation and the learner never skip one.
    /// </summary>
    internal IReadOnlyList<(string Name, IReadOnlyDictionary<string, string?> Systems)> CodeSystems() =>
    [
        .. MeasuredCatalogs().Select(catalog => (catalog.Name, SystemsOf(catalog.Catalog, item => item.System))),
        .. CodedCatalogs().Select(catalog => (catalog.Name, SystemsOf(catalog.Catalog, item => item.System))),
        ("drug", SystemsOf(Drug, drug => drug.System)),
        ("microTest", SystemsOf(MicroTest, test => test.System)),
        ("antibiotic", SystemsOf(Antibiotic, antibiotic => antibiotic.System)),
    ];

    private static IReadOnlyDictionary<string, string?> SystemsOf<T>(IReadOnlyDictionary<string, T> catalog, Func<T, string?> system) =>
        catalog.ToDictionary(entry => entry.Key, entry => system(entry.Value), StringComparer.Ordinal);
}
