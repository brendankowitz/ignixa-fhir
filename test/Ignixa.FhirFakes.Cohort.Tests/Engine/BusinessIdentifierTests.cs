// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// Every resource carries one business identifier with a source-style key, distinct from its id: the patient's
/// medical record number, a structural key prefixed by it for every other patient-scoped kind (the kind, then the
/// resource's local-key tuple), and one prefixed by the facility for the facility-scoped kinds.
/// </summary>
public partial class BusinessIdentifierTests
{
    private const ulong Seed = 42;
    private const int PatientsPerFacility = 64;

    private static readonly ResourceKind[] SequencedKinds =
        [ResourceKind.HospitalCondition, ResourceKind.EdCondition, ResourceKind.HospitalProcedure, ResourceKind.EdProcedure, ResourceKind.IcuProcedure];

    [Fact]
    public void GivenRun_WhenIdentifiersRead_ThenEveryResourceHasOneSourceStyleKeyDistinctFromItsId()
    {
        // Arrange
        EffectiveModel model = EngineRuns.Patched("""{"topology":{"patientsPerFacility":64}}""");
        InMemoryResourceWriter run = EngineRuns.GenerateRun(model, Seed, 0, 200);
        Dictionary<string, string> mrnByPatient = EngineRuns.Parse(run, ResourceKind.Patient)
            .ToDictionary(p => $"Patient/{p["id"]}", p => Value(p));

        // Act / Assert
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            List<JsonObject> resources = [.. EngineRuns.Parse(run, kind.Kind)];
            resources.ShouldNotBeEmpty(kind.Name);
            foreach (JsonObject resource in resources)
            {
                JsonArray identifiers = resource["identifier"]!.AsArray();
                identifiers.Count.ShouldBe(1, kind.Name);
                Uri.IsWellFormedUriString((string)identifiers[0]!["system"]!, UriKind.Absolute).ShouldBeTrue(kind.Name);
                string value = Value(resource);
                value.ShouldNotBe((string)resource["id"]!, kind.Name);
                value.ShouldNotContain((string)resource["id"]!);
                ExpectedPattern(kind.Kind, resource, mrnByPatient).IsMatch(value).ShouldBeTrue($"{kind.Name} identifier '{value}'");
            }
        }
    }

    [Fact]
    public void GivenPatients_WhenIdentified_ThenMedicalRecordNumbersAreConsecutiveNineDigitNumbers()
    {
        // Act
        long[] mrns = [.. EngineRuns.Parse(EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, 50), ResourceKind.Patient).Select(p => long.Parse(Value(p)))];

        // Assert: consecutive patient indices get consecutive numbers, so they are distinct by construction.
        mrns.ShouldAllBe(mrn => mrn >= 100_000_000 && mrn < 1_000_000_000);
        mrns.Select((mrn, i) => mrn - i).Distinct().Count().ShouldBe(1);
        long otherSeed = long.Parse(Value(EngineRuns.Parse(EngineRuns.Generate(EngineRuns.GoldenModel, Seed + 1, 0, 1), ResourceKind.Patient).Single()));
        otherSeed.ShouldNotBe(mrns[0]);
    }

    [Fact]
    public void GivenTwoThousandPatientsAndTheirFacilities_WhenIdentifiersCollected_ThenUniquePerSystem()
    {
        // Arrange: 32 facilities, so facility-scoped identifiers are checked across facilities too, and full chart and lab
        // density, so heavy patients put many identifiers in one (patient, system). Uniqueness is by construction (see
        // BusinessIdentifiersTests); this census catches a provider passing the wrong tuple.
        EffectiveModel model = EngineRuns.Patched("""{"topology":{"patientsPerFacility":64},"volumes":{"chart":{"density":1},"lab":{"density":1}}}""");
        var writer = new IdentifierCollector();
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed));

        // Act
        for (long i = 0; i < 2000; i++)
        {
            if (i % PatientsPerFacility == 0)
            {
                engine.GenerateReference(i / PatientsPerFacility, writer);
            }

            engine.GeneratePatient(i, writer);
        }

        // Assert
        writer.Systems.ShouldBe(model.Model.Canonicals.Where(c => c.Key.EndsWith("IdentifierSystem", StringComparison.Ordinal)).Select(c => c.Value), ignoreOrder: true);
        writer.Total.ShouldBeGreaterThan(500_000);
        writer.Duplicates.ShouldBeEmpty();
    }

    private static Regex ExpectedPattern(ResourceKind kind, JsonObject resource, Dictionary<string, string> mrnByPatient)
    {
        if (kind == ResourceKind.Organization)
        {
            return FacilityNumber();
        }

        string kindField = ((int)kind).ToString("D2", CultureInfo.InvariantCulture);
        if (kind is ResourceKind.Location or ResourceKind.MedicationCatalogEntry or ResourceKind.CompoundMedication)
        {
            return new Regex($"^[0-9]+-{kindField}(-.+)?$", RegexOptions.CultureInvariant);
        }

        if (kind == ResourceKind.Patient)
        {
            return MedicalRecordNumber();
        }

        string mrn = Regex.Escape(mrnByPatient[(string)resource["subject"]!["reference"]!]);
        if (SequencedKinds.Contains(kind))
        {
            // The encounter's identifier (hospital 05, ED 06 or ICU 07, then the stay ordinal) and the 1-based sequence.
            return new Regex($"^{mrn}-0[567]-(0|[1-9][0-9]*)-[1-9][0-9]*$", RegexOptions.CultureInvariant);
        }

        (int arity, bool tail) = BusinessIdentifiers.ShapeOf(kind);
        string fields = string.Concat(Enumerable.Repeat("-(0|[1-9][0-9]*)", arity));
        return new Regex($"^{mrn}-{kindField}{fields}{(tail ? "-.+" : string.Empty)}$", RegexOptions.CultureInvariant);
    }

    private static string Value(JsonObject resource) => (string)resource["identifier"]![0]!["value"]!;

    [GeneratedRegex("^[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex FacilityNumber();


    [GeneratedRegex("^[1-9][0-9]{8}$", RegexOptions.CultureInvariant)]
    private static partial Regex MedicalRecordNumber();

    // Reads each resource's first identifier straight from its bytes: every emitter writes the identifier as
    // "identifier":[{"system":"…","value":"…"}] (encounters with a "use" before the system), and neither systems nor
    // values contain escapes.
    private sealed class IdentifierCollector : IResourceWriter
    {
        private static readonly byte[] IdentifierMarker = Encoding.UTF8.GetBytes("\"identifier\":[{");
        private static readonly byte[] SystemMarker = Encoding.UTF8.GetBytes("\"system\":\"");
        private static readonly byte[] ValueMarker = Encoding.UTF8.GetBytes("\",\"value\":\"");

        private readonly Dictionary<string, HashSet<string>> _bySystem = new(StringComparer.Ordinal);

        public List<string> Duplicates { get; } = [];

        public IReadOnlyCollection<string> Systems => _bySystem.Keys;

        public long Total { get; private set; }

        public void Write(ResourceKind kind, ReadOnlySpan<byte> resourceJson)
        {
            int identifierStart = resourceJson.IndexOf(IdentifierMarker);
            if (identifierStart < 0)
            {
                throw new ShouldAssertException($"{kind} has no identifier.");
            }

            ReadOnlySpan<byte> rest = resourceJson[(identifierStart + IdentifierMarker.Length)..];
            rest = rest[(rest.IndexOf(SystemMarker) + SystemMarker.Length)..];
            int systemEnd = rest.IndexOf(ValueMarker);
            string system = Encoding.UTF8.GetString(rest[..systemEnd]);
            rest = rest[(systemEnd + ValueMarker.Length)..];
            string value = Encoding.UTF8.GetString(rest[..rest.IndexOf((byte)'"')]);

            if (!_bySystem.TryGetValue(system, out HashSet<string>? values))
            {
                values = new HashSet<string>(StringComparer.Ordinal);
                _bySystem.Add(system, values);
            }

            if (!values.Add(value))
            {
                Duplicates.Add($"{system}|{value}");
            }

            Total++;
        }
    }
}
