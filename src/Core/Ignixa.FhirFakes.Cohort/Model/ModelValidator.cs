// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Semantic checks on a deserialized model. Builds every distribution so its errors surface at their
/// full JSONPath, and collects every error rather than stopping at the first. Sections run in document
/// order, so the error list is deterministic.
/// </summary>
internal static class ModelValidator
{
    public const int SupportedModelVersion = 1;

    public const string TimeZoneRule = "us-eastern";

    private static readonly string[] Genders = ["female", "male", "other", "unknown"];

    // The coded catalogs whose codes may name a procedure category and body site.
    private static readonly string[] ProcedureCatalogs = ["procedure", "edProcedure", "icuProcedure"];

    private const string VersionPath = "$.modelVersion";

    // Upper bounds that keep every timeline sum far inside the epoch-second range of a long (1,000 stays of 36,500-day
    // stays and gaps span about 2 * 10^5 years) and every scaled count inside an int (10^6 counts times a density of
    // 10^3 is 10^9 < 2^31), so finite but absurd values are model errors rather than wrapped instants or overflows.
    private const double MaxDurationDays = 36_500;
    private const double MaxStaysPerPatient = 1_000;
    private const double MaxCount = 1_000_000;
    private const double MaxDensity = 1_000;
    private const double MaxMessinessScale = 1_000;
    private const double MaxAgeYears = 150;
    private const double MaxDosing = 1_000_000;
    private const int MaxInfusionMinutes = 1_440;

    // FHIR dates have four-digit years.
    private const double MaxBirthYear = 9_999;

    // The mean Gregorian year, converting a timeline span to years for the span bound.
    private const double DaysPerYear = 365.2425;

    /// <summary>
    /// The volume groups a density dial (<c>volumes.&lt;group&gt;.density</c>) can name: every <see cref="VolumeGroup"/>
    /// member of <see cref="VolumesSection"/>, by JSON name in ordinal order, read from the serializer's metadata so a
    /// group added to the record is accepted without editing a second list. Each is a root-event group whose children
    /// follow by <c>chains</c>, so thinning one never orphans a resource.
    /// </summary>
    public static IReadOnlyList<string> DensityGroups { get; } = JsonNamesOf(typeof(VolumesSection), typeof(VolumeGroup));

    /// <summary>The providers a fidelity tier (<c>fidelity.&lt;provider&gt;</c>) can name, by JSON name in ordinal order.</summary>
    public static IReadOnlyList<string> FidelityProviders { get; } = JsonNamesOf(typeof(FidelitySection), typeof(string));

    /// <summary>
    /// Checks that <paramref name="group"/> names a volume group (exactly, case-sensitively). A resource kind, an
    /// encounter or a specimen is not a group: those follow from their groups and the skeleton.
    /// </summary>
    /// <returns>The error at <c>$.volumes.&lt;group&gt;</c> listing <see cref="DensityGroups"/>, or <see langword="null"/>.</returns>
    public static ModelError? DensityGroupError(string group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return DensityGroups.Contains(group, StringComparer.Ordinal)
            ? null
            : new ModelError(
                ModelPath.Property("$.volumes", group),
                $"'{group}' is not a volume group; density applies to one of {string.Join(", ", DensityGroups)}.");
    }

    /// <summary>Checks that <paramref name="provider"/> names a provider with a fidelity tier (exactly, case-sensitively).</summary>
    /// <returns>The error at <c>$.fidelity.&lt;provider&gt;</c> listing <see cref="FidelityProviders"/>, or <see langword="null"/>.</returns>
    public static ModelError? FidelityProviderError(string provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return FidelityProviders.Contains(provider, StringComparer.Ordinal)
            ? null
            : new ModelError(
                ModelPath.Property("$.fidelity", provider),
                $"'{provider}' has no fidelity tier; expected one of {string.Join(", ", FidelityProviders)}.");
    }

    /// <summary>
    /// Checks <c>modelVersion</c> on the merged document, before deserialization: a document of another
    /// version almost certainly has members this engine cannot map, and the version is the error that
    /// explains them. The version must be present and be the JSON integer 1.
    /// </summary>
    /// <returns>The error, or <see langword="null"/> when the version is supported.</returns>
    public static ModelError? ValidateVersion(JsonObject merged)
    {
        ArgumentNullException.ThrowIfNull(merged);
        if (!merged.TryGetPropertyValue("modelVersion", out JsonNode? version) || version is null)
        {
            return new ModelError(VersionPath, string.Create(CultureInfo.InvariantCulture, $"modelVersion is required and must be {SupportedModelVersion}."));
        }

        // The raw text, so 1.0, "1" and true are rejected like any other value that is not the integer 1.
        string raw = version.ToJsonString();
        return int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) && number == SupportedModelVersion
            ? null
            : new ModelError(VersionPath, string.Create(CultureInfo.InvariantCulture, $"modelVersion {raw} is not supported; this engine reads version {SupportedModelVersion}."));
    }

    /// <summary>
    /// Checks a model deserialized from a document that passed <see cref="ValidateVersion"/>.
    /// </summary>
    public static IReadOnlyList<ModelError> Validate(CohortModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        List<ModelError> errors = [];

        if (!string.Equals(model.Flavor, CohortInfo.FlavorName, StringComparison.Ordinal))
        {
            errors.Add(new ModelError("$.flavor", $"flavor must be '{CohortInfo.FlavorName}' but is '{model.Flavor}'."));
        }

        ValidateCanonicals(model.Canonicals, errors);
        int timelineErrors = errors.Count;
        if (Required(model.Population, "$.population", errors) is { } population)
        {
            ValidatePopulation(population, errors);
        }

        if (Required(model.Timeline, "$.timeline", errors) is { } timeline)
        {
            ValidateTimeline(timeline, errors);
        }

        if (Required(model.Topology, "$.topology", errors) is { } topology)
        {
            ValidateTopology(topology, errors);
        }

        // The span bound reads each distribution's extremes, so it needs all three sections present and valid.
        if (errors.Count == timelineErrors)
        {
            ValidateTimelineSpan(model.Population, model.Timeline, model.Topology, errors);
        }

        IReadOnlyCollection<string> losBins = model.Topology is null ? [] : [.. model.Topology.LosBins.Keys];
        ValidateVolumes(model.Volumes, losBins, errors);
        ValidateChains(model.Chains, errors);
        ValidateItems(model.Items, model.Messiness, errors);
        ValidateCodes(model.Items, errors);
        ValidateCodeSystems(model.Items, model.Canonicals, errors);
        ValidatePanels(model.Panels, model.Items.Lab, labVolumes: model.Volumes.Lab is not null, errors);
        ValidateCodedVolumes(model.Volumes, model.Items, errors);
        ValidateFormularyVolumes(model.Volumes, model.Items, errors);
        ValidateMicrobiologyVolumes(model.Volumes, model.Chains, model.Items, errors);
        ValidateBaselines(model.Baselines, model.Items, errors);
        ValidateMessiness(model.Messiness, model.Canonicals, errors);
        ValidateFidelity(model.Fidelity, errors);
        return errors;
    }

    private static void ValidateCanonicals(IReadOnlyDictionary<string, string> canonicals, List<ModelError> errors)
    {
        foreach ((string role, string url) in canonicals)
        {
            if (!IsAbsoluteUri(url))
            {
                errors.Add(new ModelError(ModelPath.Property("$.canonicals", role), $"Canonicals must be absolute URIs but '{url}' is not."));
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="url"/> is an absolute URI, as canonicals and code systems must be. On Unix a rooted path
    /// parses as an absolute file: URI, so file URIs are rejected explicitly.
    /// </summary>
    public static bool IsAbsoluteUri(string? url) => url is not null && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && !uri.IsFile;

    /// <summary>
    /// Whether <paramref name="value"/> is a FHIR <c>code</c> (and may be a unit, which is written as one): characters and
    /// single spaces between them, no space at either end.
    /// </summary>
    public static bool IsCode([NotNullWhen(true)] string? value)
    {
        if (!IsText(value) || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            if (char.IsWhiteSpace(value[i]) && char.IsWhiteSpace(value[i - 1]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a FHIR <c>string</c> with something to read, of characters that JSON and the XHTML
    /// of a narrative can both hold: no control character but tab, line feed and carriage return.
    /// </summary>
    public static bool IsText([NotNullWhen(true)] string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            if (i + 1 < value.Length && char.IsSurrogatePair(value[i], value[i + 1]))
            {
                i++;
            }
            else if (!XmlConvert.IsXmlChar(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    // Every catalog is keyed by the code its records carry. Drug codes have a rule of their own (ValidateDrugs).
    private static void ValidateCodes(ItemsSection items, List<ModelError> errors)
    {
        foreach ((string catalog, IReadOnlyDictionary<string, string?> systems) in items.CodeSystems().Where(catalog => catalog.Name != "drug"))
        {
            foreach (string code in systems.Keys)
            {
                Code(code, ModelPath.Property(ModelPath.Property("$.items", catalog), code), "The key", errors);
            }
        }
    }

    // A catalog entry's system is an absolute URI other than the local code system: the engine writes code-system
    // fallbacks there, so a code declared in it could not be told from a fallback.
    private static void ValidateCodeSystems(ItemsSection items, IReadOnlyDictionary<string, string> canonicals, List<ModelError> errors)
    {
        string? local = canonicals.GetValueOrDefault(CohortShapes.LocalCodeSystemKey);
        foreach ((string catalog, IReadOnlyDictionary<string, string?> systems) in items.CodeSystems())
        {
            foreach ((string code, string? system) in systems)
            {
                if (system is null)
                {
                    continue;
                }

                string path = $"{ModelPath.Property(ModelPath.Property("$.items", catalog), code)}.system";
                if (!IsAbsoluteUri(system))
                {
                    errors.Add(new ModelError(path, $"system must be an absolute URI but '{system}' is not."));
                }
                else if (string.Equals(system, local, StringComparison.Ordinal))
                {
                    errors.Add(new ModelError(
                        path,
                        $"system is canonicals.{CohortShapes.LocalCodeSystemKey}, where code-system fallbacks are written, so its codes would read as fallbacks."));
                }
            }
        }

        foreach ((string name, CompoundSpec compound) in items.Compound)
        {
            string path = $"{ModelPath.Property("$.items.compound", name)}.system";
            if (compound.System is not { } system)
            {
                continue;
            }

            if (compound.Code is null)
            {
                errors.Add(new ModelError(path, "system names the system of the compound's code, so it needs a code."));
            }
            else if (!IsAbsoluteUri(system))
            {
                errors.Add(new ModelError(path, $"system must be an absolute URI but '{system}' is not."));
            }
            else if (string.Equals(system, local, StringComparison.Ordinal))
            {
                errors.Add(new ModelError(
                    path,
                    $"system is canonicals.{CohortShapes.LocalCodeSystemKey}, where code-system fallbacks are written, so its codes would read as fallbacks."));
            }
        }
    }

    private static void ValidatePopulation(PopulationSection population, List<ModelError> errors)
    {
        Numeric(population.BirthYear, "$.population.birthYear", minimum: 1, maximum: MaxBirthYear, errors);
        Numeric(population.AgeAtFirstAdmission, "$.population.ageAtFirstAdmission", minimum: 0, maximum: MaxAgeYears, errors);
        if (Categorical(population.Gender, "$.population.gender", errors) is { } gender)
        {
            foreach (string key in gender.Keys.Where(key => !Genders.Contains(key, StringComparer.Ordinal)))
            {
                errors.Add(new ModelError(
                    ModelPath.Property("$.population.gender.weights", key),
                    $"'{key}' is not a FHIR administrative gender; expected one of {string.Join(", ", Genders)}."));
            }
        }

        Share(population.DeceasedShare, "$.population.deceasedShare", errors);
    }

    // The latest discharge a patient can reach: the latest birth, the oldest first admission, then the most stays, each
    // after the longest ED wait and stay, with the longest gap between stays. It must fall before MaxBirthYear, leaving
    // that last four-digit year for what follows a discharge (location overruns and result lags of hours), so no
    // instant reaches year 10000.
    private static void ValidateTimelineSpan(PopulationSection population, TimelineSection timeline, TopologySection topology, List<ModelError> errors)
    {
        double birthYear = Highest(population.BirthYear);
        double age = Highest(population.AgeAtFirstAdmission);
        double stays = Math.Round(Highest(topology.StaysPerPatient), MidpointRounding.AwayFromZero);
        double stayDays = (Highest(timeline.EdToAdmissionHours) / 24) + Highest(topology.LosDays);
        double spanDays = (stays * stayDays) + ((stays - 1) * Highest(timeline.InterAdmissionGapDays));
        double latestYear = birthYear + age + (spanDays / DaysPerYear);
        if (latestYear >= MaxBirthYear)
        {
            errors.Add(new ModelError(
                "$.population.birthYear",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"birthYear reaches {birthYear}, and with ageAtFirstAdmission up to {age} years and up to {stays} stays spanning up to {spanDays:0.#} days ($.timeline, $.topology) a discharge can reach year {latestYear:0.##}; it must fall before year {MaxBirthYear} so every event keeps a four-digit year.")));
        }
    }

    private static void ValidateTimeline(TimelineSection timeline, List<ModelError> errors)
    {
        if (!string.Equals(timeline.TimeZone, TimeZoneRule, StringComparison.Ordinal))
        {
            errors.Add(new ModelError("$.timeline.timeZone", $"timeZone must be '{TimeZoneRule}', the only rule the engine owns, but is '{timeline.TimeZone}'."));
        }

        Numeric(timeline.InterAdmissionGapDays, "$.timeline.interAdmissionGapDays", minimum: 0, maximum: MaxDurationDays, errors);
        Numeric(timeline.EdToAdmissionHours, "$.timeline.edToAdmissionHours", minimum: 0, maximum: MaxDurationDays * 24, errors);
    }

    private static void ValidateTopology(TopologySection topology, List<ModelError> errors)
    {
        Numeric(topology.StaysPerPatient, "$.topology.staysPerPatient", minimum: 1, maximum: MaxStaysPerPatient, errors);
        Numeric(topology.LosDays, "$.topology.losDays", minimum: 0, maximum: MaxDurationDays, errors);
        ValidateLosBins(topology.LosBins, errors);
        Share(topology.EdShare, "$.topology.edShare", errors);
        Share(topology.IcuShare, "$.topology.icuShare", errors);
        Numeric(topology.IcuLosDays, "$.topology.icuLosDays", minimum: 0, maximum: MaxDurationDays, errors);
        if (topology.PatientsPerFacility < 1)
        {
            errors.Add(new ModelError(
                "$.topology.patientsPerFacility",
                string.Create(CultureInfo.InvariantCulture, $"patientsPerFacility must be at least 1 but is {topology.PatientsPerFacility}.")));
        }

        ValidateUnits(topology.Units, errors);
        ValidateHospitalizationCodes(
            topology.AdmitSource,
            "$.topology.admitSource",
            EncounterTerminology.WeightedAdmitSources,
            EncounterTerminology.EmergencyAdmitSource,
            "stays arriving through the ED",
            errors);
        ValidateHospitalizationCodes(
            topology.DischargeDisposition,
            "$.topology.dischargeDisposition",
            EncounterTerminology.WeightedDischargeDispositions,
            EncounterTerminology.ExpiredDisposition,
            "the last stay of a patient who dies",
            errors);
    }

    // The reserved code is assigned by the engine from the skeleton, so a weight on it would contradict the skeleton.
    private static void ValidateHospitalizationCodes(
        DistributionSpec? spec, string path, IEnumerable<string> allowed, string reserved, string reservedFor, List<ModelError> errors)
    {
        if (spec is null || Categorical(spec, path, errors) is not { } distribution)
        {
            return;
        }

        string[] codes = [.. allowed];
        foreach (string key in distribution.Keys.Where(key => !codes.Contains(key, StringComparer.Ordinal)))
        {
            errors.Add(new ModelError(
                ModelPath.Property($"{path}.weights", key),
                key == reserved
                    ? $"'{key}' is reserved: the engine assigns it to {reservedFor}."
                    : $"'{key}' is not an allowed code; expected one of {string.Join(", ", codes)}."));
        }
    }

    private static void ValidateUnits(IReadOnlyDictionary<string, UnitSpec> units, List<ModelError> errors)
    {
        foreach ((string key, UnitSpec unit) in units)
        {
            string path = ModelPath.Property("$.topology.units", key);
            Text(unit.Name, path, "name", errors);
            if (unit.Role is null || LocationTerminology.RoleType(unit.Role) is null)
            {
                errors.Add(new ModelError($"{path}.role", $"role must be one of {string.Join(", ", LocationTerminology.Roles)} but is '{unit.Role}'."));
            }

            if (unit.PhysicalType is null || LocationTerminology.UnitPhysicalTypeDisplay(unit.PhysicalType) is null)
            {
                errors.Add(new ModelError(
                    $"{path}.physicalType",
                    $"physicalType must be a location-physical-type code for a place within a building ({string.Join(", ", LocationTerminology.UnitPhysicalTypes)}) but is '{unit.PhysicalType}'."));
            }
        }
    }

    private static void ValidateLosBins(IReadOnlyDictionary<string, LosBin> bins, List<ModelError> errors)
    {
        const string BinsPath = "$.topology.losBins";
        int openBins = 0;
        HashSet<double> bounds = [];
        foreach ((string name, LosBin bin) in bins)
        {
            if (bin.UpperDays is not { } upper)
            {
                openBins++;
            }
            else if (!double.IsFinite(upper) || upper <= 0)
            {
                errors.Add(new ModelError(
                    $"{ModelPath.Property(BinsPath, name)}.upperDays",
                    string.Create(CultureInfo.InvariantCulture, $"upperDays must be finite and greater than 0 but is {upper}.")));
            }
            else if (!bounds.Add(upper))
            {
                errors.Add(new ModelError(BinsPath, string.Create(CultureInfo.InvariantCulture, $"Two bins share upperDays {upper}; bounds must be distinct.")));
            }
        }

        if (openBins != 1)
        {
            errors.Add(new ModelError(
                BinsPath,
                string.Create(CultureInfo.InvariantCulture, $"Exactly one bin must be open-ended (upperDays null or absent) so the bins cover every stay, but {openBins} are.")));
        }
    }

    private static void ValidateVolumes(VolumesSection volumes, IReadOnlyCollection<string> losBins, List<ModelError> errors)
    {
        if (volumes.MaxResourcesPerPatient is < 1)
        {
            errors.Add(new ModelError(
                "$.volumes.maxResourcesPerPatient",
                string.Create(CultureInfo.InvariantCulture, $"maxResourcesPerPatient must be at least 1 when set but is {volumes.MaxResourcesPerPatient}.")));
        }

        foreach ((string name, VolumeGroup? group) in volumes.Groups())
        {
            ValidateVolumeGroup(group, ModelPath.Property("$.volumes", name), losBins, errors);
        }
    }

    private static void ValidateVolumeGroup(VolumeGroup? group, string path, IReadOnlyCollection<string> losBins, List<ModelError> errors)
    {
        if (group is null)
        {
            return;
        }

        if (!(group.Density is >= 0 and <= MaxDensity))
        {
            errors.Add(new ModelError(
                $"{path}.density",
                string.Create(CultureInfo.InvariantCulture, $"density must be between 0 and {MaxDensity} but is {group.Density}.")));
        }

        string countsPath = $"{path}.counts";
        foreach ((string bin, DistributionSpec counts) in group.Counts)
        {
            string binPath = ModelPath.Property(countsPath, bin);
            if (!losBins.Contains(bin, StringComparer.Ordinal))
            {
                errors.Add(new ModelError(binPath, $"'{bin}' is not a bin of topology.losBins."));
                continue;
            }

            Numeric(counts, binPath, minimum: 0, maximum: MaxCount, errors);
        }

        string[] missing = [.. losBins.Where(bin => !group.Counts.ContainsKey(bin)).Order(StringComparer.Ordinal)];
        if (missing.Length > 0)
        {
            errors.Add(new ModelError(countsPath, $"Every LOS bin needs a count distribution; missing {string.Join(", ", missing)}."));
        }
    }

    private static void ValidateChains(IReadOnlyDictionary<string, ChainSpec> chains, List<ModelError> errors)
    {
        foreach ((string name, ChainSpec chain) in chains)
        {
            string path = ModelPath.Property("$.chains", name);
            if (!ChainNames.All.Contains(name, StringComparer.Ordinal))
            {
                errors.Add(new ModelError(path, $"'{name}' is not a chain the engine reads; expected one of {string.Join(", ", ChainNames.All)}."));
                continue;
            }

            Share(chain.Share, $"{path}.share", errors);

            // The share already counts the parents without a child, so a chained parent has at least one.
            Numeric(chain.Children, $"{path}.children", minimum: 1, maximum: MaxCount, errors);
        }
    }

    private static void ValidateItems(ItemsSection items, MessinessSection messiness, List<ModelError> errors)
    {
        foreach ((string name, IReadOnlyDictionary<string, ItemSpec> catalog, ResourceKind kind) in items.MeasuredCatalogs())
        {
            ValidateCatalog(catalog, ModelPath.Property("$.items", name), CanInjectImplausibleValue(messiness, kind), errors);
        }

        ValidateDrugs(items.Drug, errors);
        ValidateCompounds(items.Compound, items.Drug, errors);
        foreach ((string name, IReadOnlyDictionary<string, CodedItemSpec> catalog) in items.CodedCatalogs())
        {
            ValidateCodedCatalog(catalog, ModelPath.Property("$.items", name), ProcedureCatalogs.Contains(name), errors);
        }

        ValidateMicroTests(items.MicroTest, errors);
        ValidateAntibiotics(items.Antibiotic, errors);
    }

    private static void ValidateMicroTests(IReadOnlyDictionary<string, MicroTestSpec> tests, List<ModelError> errors)
    {
        foreach ((string code, MicroTestSpec test) in tests)
        {
            string path = ModelPath.Property("$.items.microTest", code);
            Text(test.Display, path, "display", errors);
            Weight(test.Weight, path, errors);
            Code(test.SpecimenType, $"{path}.specimenType", "specimenType", errors);
            Text(test.SpecimenDisplay, path, "specimenDisplay", errors);
            if (test.Positivity is { } positivity)
            {
                Share(positivity, $"{path}.positivity", errors);
            }
        }
    }

    private static void ValidateAntibiotics(IReadOnlyDictionary<string, AntibioticSpec> antibiotics, List<ModelError> errors)
    {
        foreach ((string code, AntibioticSpec antibiotic) in antibiotics)
        {
            string path = ModelPath.Property("$.items.antibiotic", code);
            Text(antibiotic.Display, path, "display", errors);
            Weight(antibiotic.Weight, path, errors);
            int errorCount = errors.Count;
            Share(antibiotic.Resistant, $"{path}.resistant", errors);
            Share(antibiotic.Intermediate, $"{path}.intermediate", errors);
            if (errors.Count == errorCount && antibiotic.Resistant + antibiotic.Intermediate > 1)
            {
                errors.Add(new ModelError(
                    $"{path}.intermediate",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"resistant ({antibiotic.Resistant}) and intermediate ({antibiotic.Intermediate}) shares must sum to at most 1; the rest are susceptible.")));
            }
        }
    }

    // A specimen is cultured by a test, a grown culture names organisms, and a tested organism has antibiotics, so each
    // catalog is needed exactly when the volume and the chains leading to it are set; a weight error already reported
    // explains a bad total, so it is not repeated.
    private static void ValidateMicrobiologyVolumes(VolumesSection volumes, IReadOnlyDictionary<string, ChainSpec> chains, ItemsSection items, List<ModelError> errors)
    {
        if (volumes.Microbiology is null)
        {
            return;
        }

        RequirePositive("microTest", items.MicroTest.Values.Select(test => test.Weight), "volumes.microbiology is set");
        if (!chains.ContainsKey(ChainNames.TestToOrganism))
        {
            return;
        }

        RequirePositive("organism", items.Organism.Values.Select(organism => organism.Weight), $"volumes.microbiology and chains.{ChainNames.TestToOrganism} are set");
        if (chains.ContainsKey(ChainNames.OrganismToSusceptibility))
        {
            RequirePositive(
                "antibiotic",
                items.Antibiotic.Values.Select(antibiotic => antibiotic.Weight),
                $"volumes.microbiology, chains.{ChainNames.TestToOrganism} and chains.{ChainNames.OrganismToSusceptibility} are set");
        }

        void RequirePositive(string catalog, IEnumerable<double> weights, string reason)
        {
            double[] all = [.. weights];
            if (all.All(weight => double.IsFinite(weight) && weight >= 0) && !all.Any(weight => weight > 0))
            {
                errors.Add(new ModelError(ModelPath.Property("$.items", catalog), $"{reason}, so items.{catalog} needs at least one entry with a weight greater than 0."));
            }
        }
    }

    // A procedure code may carry a SNOMED CT category and body site, each a code with its display; other codes carry neither.
    private static void ValidateCodedCatalog(IReadOnlyDictionary<string, CodedItemSpec> catalog, string catalogPath, bool procedures, List<ModelError> errors)
    {
        foreach ((string code, CodedItemSpec item) in catalog)
        {
            string path = ModelPath.Property(catalogPath, code);
            Text(item.Display, path, "display", errors);

            Weight(item.Weight, path, errors);
            if (!procedures)
            {
                foreach ((string field, string? value) in new[] { ("category", item.Category), ("categoryDisplay", item.CategoryDisplay), ("bodySite", item.BodySite), ("bodySiteDisplay", item.BodySiteDisplay) })
                {
                    if (value is not null)
                    {
                        errors.Add(new ModelError($"{path}.{field}", $"{field} applies to procedure codes only (items.procedure, items.edProcedure, items.icuProcedure)."));
                    }
                }

                continue;
            }

            CodingPair(item.Category, item.CategoryDisplay, path, "category", errors);
            CodingPair(item.BodySite, item.BodySiteDisplay, path, "bodySite", errors);
        }

        static void CodingPair(string? value, string? display, string path, string field, List<ModelError> errors)
        {
            if (value is null && display is null)
            {
                return;
            }

            Code(value, $"{path}.{field}", field, errors);
            Text(display, path, field + "Display", errors);
        }
    }

    // Every event of a coded volume group picks a code, so a group that is set needs a code to pick; a weight error
    // already reported explains a bad total, so it is not repeated.
    private static void ValidateCodedVolumes(VolumesSection volumes, ItemsSection items, List<ModelError> errors)
    {
        (string Group, VolumeGroup? Volume, string Catalog, IReadOnlyDictionary<string, CodedItemSpec> Codes)[] uses =
        [
            ("diagnosis", volumes.Diagnosis, "diagnosis", items.Diagnosis),
            ("edDiagnosis", volumes.EdDiagnosis, "diagnosis", items.Diagnosis),
            ("procedure", volumes.Procedure, "procedure", items.Procedure),
            ("edProcedure", volumes.EdProcedure, "edProcedure", items.EdProcedure),
            ("procedureEvent", volumes.ProcedureEvent, "icuProcedure", items.IcuProcedure),
            ("edMedicationStatement", volumes.EdMedicationStatement, "homeMedication", items.HomeMedication),
            ("datetimeEvent", volumes.DatetimeEvent, "datetimeEvent", items.DatetimeEvent),
        ];

        foreach ((string group, VolumeGroup? volume, string catalog, IReadOnlyDictionary<string, CodedItemSpec> codes) in uses)
        {
            bool weightsValid = codes.Values.All(item => double.IsFinite(item.Weight) && item.Weight >= 0);
            if (volume is not null && weightsValid && !codes.Values.Any(item => item.Weight > 0))
            {
                errors.Add(new ModelError(
                    ModelPath.Property("$.items", catalog),
                    $"volumes.{group} is set, so items.{catalog} needs at least one code with a weight greater than 0."));
            }
        }
    }

    private static void ValidateDrugs(IReadOnlyDictionary<string, DrugSpec> drugs, List<ModelError> errors)
    {
        foreach ((string code, DrugSpec drug) in drugs)
        {
            string path = ModelPath.Property("$.items.drug", code);

            // RxNorm concept ids are digits; it also keeps compound identities, joined from these codes, unambiguous.
            if (code.Length == 0 || !code.All(char.IsAsciiDigit))
            {
                errors.Add(new ModelError(path, $"Drug codes are RxNorm concept ids (ASCII digits) but '{code}' is not."));
            }

            Text(drug.Display, path, "display", errors);

            Weight(drug.Weight, path, errors);
            if (drug.Dosing is { } dosing)
            {
                ValidateDosing(dosing, $"{path}.dosing", errors);
            }
        }
    }

    // Every field a dosage writes: a positive dose and rate in units with UCUM codes, SNOMED CT route and method concept
    // ids, and a frequency whose doses per day the maximum dose counts.
    private static void ValidateDosing(DosingSpec dosing, string path, List<ModelError> errors)
    {
        Amount(dosing.Dose, $"{path}.dose", "dose");
        UcumUnit(dosing.Unit, "unit");
        SnomedConcept(dosing.Route, "route");
        SnomedConcept(dosing.Method, "method");
        if (DosingFrequency.DosesPerDay(dosing.Frequency) is null)
        {
            errors.Add(new ModelError(
                $"{path}.frequency",
                $"frequency must be one of {string.Join(", ", DosingFrequency.Codes)} (timing abbreviations given a whole number of times a day) but is '{dosing.Frequency}'."));
        }

        if (dosing.InfusionMinutes is { } minutes && minutes is < 1 or > MaxInfusionMinutes)
        {
            errors.Add(new ModelError(
                $"{path}.infusionMinutes",
                string.Create(CultureInfo.InvariantCulture, $"infusionMinutes must be between 1 and {MaxInfusionMinutes} but is {minutes}.")));
        }

        if (dosing.Rate is { } rate)
        {
            Amount(rate, $"{path}.rate", "rate");
            if (dosing.RateUnit is null)
            {
                errors.Add(new ModelError($"{path}.rateUnit", "rateUnit is required with a rate."));
            }
            else
            {
                UcumUnit(dosing.RateUnit, "rateUnit");
                if (dosing.Unit is not null && Ucum.IsCode(dosing.Unit) && Ucum.IsCode(dosing.RateUnit)
                    && Ucum.InfusionSeconds(1, dosing.Unit, 1, dosing.RateUnit) is null)
                {
                    errors.Add(new ModelError(
                        $"{path}.rateUnit",
                        $"rateUnit must be an amount per h or min in the kind of unit the dose has ('{dosing.Unit}'), since an infusion lasts its dose over its rate, but is '{dosing.RateUnit}'."));
                }
            }
        }
        else if (dosing.RateUnit is not null)
        {
            errors.Add(new ModelError($"{path}.rate", "rate is required with a rateUnit."));
        }

        void Amount(double value, string valuePath, string field)
        {
            if (!(value > 0 && value <= MaxDosing))
            {
                errors.Add(new ModelError(
                    valuePath,
                    string.Create(CultureInfo.InvariantCulture, $"{field} must be above 0 and at most {MaxDosing} but is {value}.")));
            }
        }

        void UcumUnit(string? unit, string field)
        {
            if (unit is null || !Ucum.IsCode(unit))
            {
                errors.Add(new ModelError(
                    $"{path}.{field}",
                    $"{field} must be a UCUM code the engine knows ({string.Join(", ", Ucum.Known.Order(StringComparer.Ordinal))}) but is '{unit}'."));
            }
        }

        void SnomedConcept(string? code, string field)
        {
            if (string.IsNullOrEmpty(code) || !code.All(char.IsAsciiDigit))
            {
                errors.Add(new ModelError($"{path}.{field}", $"{field} must be a SNOMED CT concept id (ASCII digits) but is '{code}'."));
            }
        }
    }

    // Every order, ED dispense and ICU administration picks a drug or compound of the formulary, so a group that is set
    // needs one to pick; a weight error already reported explains a bad total, so it is not repeated.
    private static void ValidateFormularyVolumes(VolumesSection volumes, ItemsSection items, List<ModelError> errors)
    {
        double[] weights = [.. items.Drug.Values.Select(drug => drug.Weight), .. items.Compound.Values.Select(compound => compound.Weight)];
        if (!weights.All(weight => double.IsFinite(weight) && weight >= 0) || weights.Any(weight => weight > 0))
        {
            return;
        }

        foreach ((string group, VolumeGroup? volume) in new[] { ("medication", volumes.Medication), ("edMedication", volumes.EdMedication), ("icuMedication", volumes.IcuMedication) })
        {
            if (volume is not null)
            {
                errors.Add(new ModelError(
                    "$.items.drug",
                    $"volumes.{group} is set, so items.drug or items.compound needs at least one entry with a weight greater than 0."));
            }
        }
    }

    private static void ValidateCompounds(IReadOnlyDictionary<string, CompoundSpec> compounds, IReadOnlyDictionary<string, DrugSpec> drugs, List<ModelError> errors)
    {
        Dictionary<string, string> compoundByIngredients = new(StringComparer.Ordinal);
        Dictionary<string, string> compoundByCode = new(StringComparer.Ordinal);
        foreach ((string name, CompoundSpec compound) in compounds)
        {
            string path = ModelPath.Property("$.items.compound", name);
            Text(compound.Display, path, "display", errors);

            Weight(compound.Weight, path, errors);
            if (compound.Code is { } compoundCode)
            {
                ValidateCompoundCode(compoundCode, $"{path}.code", drugs, compoundByCode, name, errors);
            }

            if (compound.Dosing is { } dosing)
            {
                ValidateDosing(dosing, $"{path}.dosing", errors);
            }

            string ingredientsPath = $"{path}.ingredients";
            if (compound.Ingredients.Count < 2)
            {
                errors.Add(new ModelError(ingredientsPath, "A compound requires at least two ingredients."));
                continue;
            }

            int errorCount = errors.Count;
            HashSet<string> seen = new(StringComparer.Ordinal);
            for (int i = 0; i < compound.Ingredients.Count; i++)
            {
                string code = compound.Ingredients[i];
                if (code is null || !drugs.ContainsKey(code))
                {
                    errors.Add(new ModelError(ModelPath.Index(ingredientsPath, i), $"'{code}' is not a code of items.drug."));
                }
                else if (!seen.Add(code))
                {
                    errors.Add(new ModelError(ModelPath.Index(ingredientsPath, i), $"'{code}' is listed twice."));
                }
            }

            // The ingredient set is the compound's identity (its id derives from it), so it must be unique.
            if (errors.Count == errorCount && !compoundByIngredients.TryAdd(compound.IngredientSetKey, name))
            {
                errors.Add(new ModelError(
                    ingredientsPath,
                    $"Compound '{compoundByIngredients[compound.IngredientSetKey]}' already has these ingredients; a compound is identified by its ingredient set."));
            }
        }
    }

    // An inline coding of a compound names it by its code alone, so the code must tell it from every drug and compound.
    private static void ValidateCompoundCode(
        string code, string path, IReadOnlyDictionary<string, DrugSpec> drugs, Dictionary<string, string> compoundByCode, string name, List<ModelError> errors)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            errors.Add(new ModelError(path, "code must not be empty; leave it out to write the compound's display as text."));
        }
        else if (!IsCode(code))
        {
            errors.Add(NotACode(path, "code"));
        }
        else if (drugs.ContainsKey(code))
        {
            errors.Add(new ModelError(path, $"'{code}' is a code of items.drug; a compound's code must name the compound, not a single drug."));
        }
        else if (!compoundByCode.TryAdd(code, name))
        {
            errors.Add(new ModelError(path, $"Compound '{compoundByCode[code]}' already has code '{code}'."));
        }
    }

    private static void ValidateCatalog(IReadOnlyDictionary<string, ItemSpec> catalog, string catalogPath, bool implausibleValueRated, List<ModelError> errors)
    {
        foreach ((string code, ItemSpec item) in catalog)
        {
            string path = ModelPath.Property(catalogPath, code);
            Text(item.Display, path, "display", errors);

            if (string.IsNullOrWhiteSpace(item.Unit))
            {
                errors.Add(new ModelError($"{path}.unit", "unit (a UCUM code) is required."));
            }
            else if (!IsCode(item.Unit))
            {
                errors.Add(NotACode($"{path}.unit", "unit"));
            }

            bool decimalsValid = item.Decimals is >= 0 and <= ScaledDecimal.MaxScale;
            if (!decimalsValid)
            {
                errors.Add(new ModelError(
                    $"{path}.decimals",
                    string.Create(CultureInfo.InvariantCulture, $"decimals must be between 0 and {ScaledDecimal.MaxScale} but is {item.Decimals}.")));
            }

            int errorCount = errors.Count;
            Numeric(item.Values, $"{path}.values", minimum: null, errors);
            bool valuesValid = errors.Count == errorCount;
            Finite(item.ReferenceLow, $"{path}.referenceLow", errors);
            Finite(item.ReferenceHigh, $"{path}.referenceHigh", errors);
            if (item.ReferenceLow is { } low && item.ReferenceHigh is { } high && high < low)
            {
                errors.Add(new ModelError(
                    $"{path}.referenceHigh",
                    string.Create(CultureInfo.InvariantCulture, $"referenceHigh {high} is below referenceLow {low}.")));
            }

            if (decimalsValid)
            {
                byte scale = (byte)item.Decimals;
                Representable(item.ReferenceLow, scale, $"{path}.referenceLow", errors);
                Representable(item.ReferenceHigh, scale, $"{path}.referenceHigh", errors);
                // The extrema bound every value the distribution can produce, so checking them checks them all.
                if (valuesValid
                    && Representable(Lowest(item.Values), scale, $"{path}.values", errors)
                    && Representable(Highest(item.Values), scale, $"{path}.values", errors)
                    && implausibleValueRated)
                {
                    ImplausibleReadingRepresentable(item, scale, $"{path}.values", errors);
                }
            }
        }
    }

    // Whether the ImplausibleValue fault can be injected into the kind's results: the dial is on and the kind is rated.
    private static bool CanInjectImplausibleValue(MessinessSection messiness, ResourceKind kind) =>
        messiness.Scale > 0
        && messiness.Faults.TryGetValue(FaultCatalogue.Get(FaultKind.ImplausibleValue).Name, out IReadOnlyDictionary<string, double>? rates)
        && rates.TryGetValue(ResourceKinds.Get(kind).Name, out double rate)
        && rate > 0;

    // The ImplausibleValue fault writes ImplausibleReading of the item's distribution's ends. The extrema bound the item's
    // reach, so a reading that fits at the bound fits.
    private static void ImplausibleReadingRepresentable(ItemSpec item, byte scale, string path, List<ModelError> errors)
    {
        double reading = ImplausibleReading.Of(Lowest(item.Values), Highest(item.Values));
        if (!ScaledDecimal.TryRound(reading, scale, out _))
        {
            errors.Add(new ModelError(
                path,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{FaultCatalogue.Get(FaultKind.ImplausibleValue).Name} is rated on this catalog's kind and writes {reading}, which cannot be written with {scale} decimals; lower decimals or the values, or unrate the fault.")));
        }
    }

    // A value is written as a scaled 64-bit integer, so at many decimals even a modest magnitude does not fit
    // (10 at 18 decimals is 10^19 units). Non-finite values are reported by Finite instead.
    private static bool Representable(double? value, byte scale, string path, List<ModelError> errors)
    {
        if (value is not { } number || !double.IsFinite(number) || ScaledDecimal.TryRound(number, scale, out _))
        {
            return true;
        }

        errors.Add(new ModelError(
            path,
            string.Create(CultureInfo.InvariantCulture, $"{number} cannot be written with {scale} decimals; lower decimals or the value.")));
        return false;
    }

    private static void ValidatePanels(IReadOnlyDictionary<string, PanelSpec> panels, IReadOnlyDictionary<string, ItemSpec> labs, bool labVolumes, List<ModelError> errors)
    {
        double totalWeight = 0;
        bool weightsValid = true;

        // Item code to the first panel (in ordinal name order) that lists it and has a correlation matrix.
        Dictionary<string, string> correlatedBy = new(StringComparer.Ordinal);
        foreach ((string name, PanelSpec panel) in panels)
        {
            string panelPath = ModelPath.Property("$.panels", name);
            if (!double.IsFinite(panel.Weight) || panel.Weight < 0)
            {
                weightsValid = false;
                errors.Add(new ModelError($"{panelPath}.weight", string.Create(CultureInfo.InvariantCulture, $"weight must be finite and at least 0 but is {panel.Weight}.")));
            }
            else
            {
                totalWeight += panel.Weight;
            }

            string itemsPath = $"{panelPath}.items";
            if (panel.Items.Count == 0)
            {
                errors.Add(new ModelError(itemsPath, "A panel requires at least one item."));
            }

            HashSet<string> seen = new(StringComparer.Ordinal);
            for (int i = 0; i < panel.Items.Count; i++)
            {
                string code = panel.Items[i];
                if (code is null || !labs.ContainsKey(code))
                {
                    errors.Add(new ModelError(ModelPath.Index(itemsPath, i), $"'{code}' is not a code of items.lab."));
                }
                else if (!seen.Add(code))
                {
                    errors.Add(new ModelError(ModelPath.Index(itemsPath, i), $"'{code}' is listed twice."));
                }
                else if (panel.Correlation is not null && !correlatedBy.TryAdd(code, name))
                {
                    // A panel's matrix also correlates its items' baselines, which exist once per patient and item.
                    errors.Add(new ModelError(
                        ModelPath.Index(itemsPath, i),
                        $"'{code}' is already in panel '{correlatedBy[code]}', which has a correlation; an item may be in only one panel with a correlation."));
                }
            }

            if (panel.Correlation is { } correlation)
            {
                CorrelationFactor.TryCreate(correlation, panel.Items.Count, $"{panelPath}.correlation", errors);
            }
        }

        // Every lab draw runs one panel, so lab volumes need one to choose; a weight error above already explains a bad total.
        if (labVolumes && weightsValid && !(totalWeight > 0))
        {
            errors.Add(new ModelError("$.panels", "volumes.lab is set, so at least one panel needs a weight greater than 0."));
        }
    }

    private static void ValidateBaselines(IReadOnlyDictionary<string, BaselineSpec> baselines, ItemsSection items, List<ModelError> errors)
    {
        IReadOnlyList<(string Name, IReadOnlyDictionary<string, ItemSpec> Catalog, ResourceKind Kind)> catalogs = items.MeasuredCatalogs();
        foreach ((string code, BaselineSpec baseline) in baselines)
        {
            string path = ModelPath.Property("$.baselines", code);
            if (baseline is null)
            {
                errors.Add(new ModelError(path, "A baseline entry is required."));
                continue;
            }

            if (!catalogs.Any(catalog => catalog.Catalog.ContainsKey(code)))
            {
                errors.Add(new ModelError(
                    path,
                    $"'{code}' is not a code of any measured catalog ({string.Join(", ", catalogs.Select(catalog => $"items.{catalog.Name}"))})."));
            }

            if (!(baseline.BetweenPatientShare >= 0 && baseline.BetweenPatientShare < 1))
            {
                errors.Add(new ModelError(
                    $"{path}.betweenPatientShare",
                    string.Create(CultureInfo.InvariantCulture, $"betweenPatientShare must be at least 0 and below 1 but is {baseline.BetweenPatientShare}.")));
            }

            if (!(baseline.Lag1 > -1 && baseline.Lag1 < 1))
            {
                errors.Add(new ModelError($"{path}.lag1", string.Create(CultureInfo.InvariantCulture, $"lag1 must be strictly between -1 and 1 but is {baseline.Lag1}.")));
            }
        }
    }

    private static void ValidateMessiness(MessinessSection messiness, IReadOnlyDictionary<string, string> canonicals, List<ModelError> errors)
    {
        if (!(messiness.Scale is >= 0 and <= MaxMessinessScale))
        {
            errors.Add(new ModelError(
                "$.messiness.scale",
                string.Create(CultureInfo.InvariantCulture, $"scale must be between 0 and {MaxMessinessScale} but is {messiness.Scale}.")));
        }

        string fallback = FaultCatalogue.Get(FaultKind.CodeSystemFallback).Name;
        if (messiness.Scale > 0
            && messiness.Faults.TryGetValue(fallback, out IReadOnlyDictionary<string, double>? fallbackRates)
            && fallbackRates.Values.Any(rate => rate > 0)
            && !canonicals.ContainsKey(CohortShapes.LocalCodeSystemKey))
        {
            errors.Add(new ModelError(
                ModelPath.Property("$.canonicals", CohortShapes.LocalCodeSystemKey),
                $"{fallback} is rated, so the model must define canonical '{CohortShapes.LocalCodeSystemKey}', the local code system it writes codes in."));
        }

        foreach ((string faultName, IReadOnlyDictionary<string, double> rates) in messiness.Faults)
        {
            string faultPath = ModelPath.Property("$.messiness.faults", faultName);
            if (!FaultCatalogue.TryGetByName(faultName, out FaultEntry? fault))
            {
                errors.Add(new ModelError(
                    faultPath,
                    $"'{faultName}' is not a catalogued fault; expected one of {string.Join(", ", FaultCatalogue.All.Select(entry => entry.Name))}."));
                continue;
            }

            foreach ((string kindName, double rate) in rates)
            {
                string ratePath = ModelPath.Property(faultPath, kindName);
                if (!ResourceKinds.TryGetByName(kindName, out ResourceKindInfo? kind) || !fault.AppliesTo.Contains(kind.Kind))
                {
                    errors.Add(new ModelError(
                        ratePath,
                        $"{faultName} does not apply to '{kindName}'; it applies to {string.Join(", ", fault.AppliesTo.Select(k => ResourceKinds.Get(k).Name))}."));
                }
                else if (!(rate is >= 0 and <= 1))
                {
                    errors.Add(new ModelError(ratePath, string.Create(CultureInfo.InvariantCulture, $"rate must be between 0 and 1 but is {rate}.")));
                }
            }
        }
    }

    private static void ValidateFidelity(FidelitySection fidelity, List<ModelError> errors)
    {
        Tier(fidelity.Labs, "$.fidelity.labs", errors);
        Tier(fidelity.Charting, "$.fidelity.charting", errors);
    }

    private static void Tier(string tier, string path, List<ModelError> errors)
    {
        if (!FidelitySection.Tiers.Contains(tier, StringComparer.Ordinal))
        {
            errors.Add(new ModelError(path, $"Fidelity tier '{tier}' is not supported; expected one of {string.Join(", ", FidelitySection.Tiers)}."));
        }
    }

    private static T? Required<T>(T? section, string path, List<ModelError> errors)
        where T : class
    {
        if (section is null)
        {
            errors.Add(new ModelError(path, "This section is required."));
        }

        return section;
    }

    private static void Share(double value, string path, List<ModelError> errors)
    {
        if (!(value >= 0 && value <= 1))
        {
            errors.Add(new ModelError(path, string.Create(CultureInfo.InvariantCulture, $"Shares must be between 0 and 1 but is {value}.")));
        }
    }

    // The pick weight of the catalog entry at path.
    private static void Weight(double weight, string path, List<ModelError> errors)
    {
        if (!double.IsFinite(weight) || weight < 0)
        {
            errors.Add(new ModelError($"{path}.weight", string.Create(CultureInfo.InvariantCulture, $"weight must be finite and at least 0 but is {weight}.")));
        }
    }

    // A required text field of the catalog entry at path.
    private static void Text(string? value, string path, string field, List<ModelError> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(new ModelError($"{path}.{field}", $"{field} is required."));
        }
        else if (!IsText(value))
        {
            errors.Add(new ModelError($"{path}.{field}", $"{field} holds a control character, which a FHIR string and the XHTML of a narrative cannot."));
        }
    }

    // A required code at path.
    private static void Code(string? value, string path, string field, List<ModelError> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(new ModelError(path, $"{field} is required."));
        }
        else if (!IsCode(value))
        {
            errors.Add(NotACode(path, field));
        }
    }

    private static ModelError NotACode(string path, string field) =>
        new(path, $"{field} is not a FHIR code: it may hold no control character, no space at either end and no two spaces together.");

    private static void Finite(double? value, string path, List<ModelError> errors)
    {
        if (value is { } number && !double.IsFinite(number))
        {
            errors.Add(new ModelError(path, "Must be a finite number."));
        }
    }

    private static void Numeric(DistributionSpec? spec, string path, double? minimum, List<ModelError> errors) =>
        Numeric(spec, path, minimum, maximum: null, errors);

    private static void Numeric(DistributionSpec? spec, string path, double? minimum, double? maximum, List<ModelError> errors)
    {
        if (spec is null)
        {
            errors.Add(new ModelError(path, "A distribution is required."));
            return;
        }

        int errorCount = errors.Count;
        RejectForeignFields(spec, path, errors);
        if (DistributionFactory.TryCreate(spec, path, errors) is null || errors.Count > errorCount)
        {
            return;
        }

        double lowest = Lowest(spec);
        if (lowest < minimum)
        {
            errors.Add(new ModelError(path, string.Create(CultureInfo.InvariantCulture, $"Values must be at least {minimum} but the distribution reaches {lowest}.")));
        }

        double highest = Highest(spec);
        if (highest > maximum)
        {
            errors.Add(new ModelError(path, string.Create(CultureInfo.InvariantCulture, $"Values must be at most {maximum} but the distribution reaches {highest}.")));
        }
    }

    private static ICategoricalDistribution? Categorical(DistributionSpec? spec, string path, List<ModelError> errors)
    {
        if (spec is null)
        {
            errors.Add(new ModelError(path, "A distribution is required."));
            return null;
        }

        int errorCount = errors.Count;
        RejectForeignFields(spec, path, errors);
        ICategoricalDistribution? distribution = DistributionFactory.TryCreateCategorical(spec, path, errors);
        return errors.Count > errorCount ? null : distribution;
    }

    // A field of another family is almost always a half-applied patch (for example a family changed
    // to const while its old knots remain), so it is an error rather than silently ignored.
    private static void RejectForeignFields(DistributionSpec spec, string path, List<ModelError> errors)
    {
        string? family = spec.Family;
        if (family is not (DistributionFactory.ConstFamily or DistributionFactory.QuantilesFamily or DistributionFactory.MixtureFamily or DistributionFactory.CategoricalFamily))
        {
            return;
        }

        Foreign(spec.Value is not null && family != DistributionFactory.ConstFamily, "value");
        Foreign(spec.Knots is not null && family != DistributionFactory.QuantilesFamily, "knots");
        Foreign(spec.Weights is not null && family != DistributionFactory.CategoricalFamily, "weights");
        Foreign(spec.Components is not null && family != DistributionFactory.MixtureFamily, "components");

        if (family == DistributionFactory.MixtureFamily && spec.Components is not null)
        {
            for (int i = 0; i < spec.Components.Count; i++)
            {
                if (spec.Components[i]?.Distribution is { } nested)
                {
                    RejectForeignFields(nested, $"{ModelPath.Index($"{path}.components", i)}.distribution", errors);
                }
            }
        }

        void Foreign(bool present, string field)
        {
            if (present)
            {
                errors.Add(new ModelError($"{path}.{field}", $"Field '{field}' does not apply to family '{family}'."));
            }
        }
    }

    // Only called on specs that built successfully, so every field read here is present and valid.
    internal static double Lowest(DistributionSpec spec) => spec.Family switch
    {
        DistributionFactory.ConstFamily => spec.Value!.Value,
        DistributionFactory.QuantilesFamily => spec.Knots![0],
        _ => spec.Components!.Where(component => component.Weight > 0).Min(component => Lowest(component.Distribution)),
    };

    // Only called on specs that built successfully; quantile knots are non-decreasing, so the last is the largest.
    internal static double Highest(DistributionSpec spec) => spec.Family switch
    {
        DistributionFactory.ConstFamily => spec.Value!.Value,
        DistributionFactory.QuantilesFamily => spec.Knots![^1],
        _ => spec.Components!.Where(component => component.Weight > 0).Max(component => Highest(component.Distribution)),
    };

    private static string[] JsonNamesOf(Type record, Type memberType) =>
        [.. CohortJson.Options.GetTypeInfo(record).Properties.Where(p => p.PropertyType == memberType).Select(p => p.Name).Order(StringComparer.Ordinal)];
}
