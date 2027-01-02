using System.Globalization;
using Firely.Fhir.Validation;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Hl7.Fhir.Specification.Source;
using Hl7.Fhir.Specification.Terminology;
using Ignixa.ProfileSliceValidationVerifier;

// Firely reports issues in its own words, so only valid or invalid is compared. Exit 0: all agree. Exit 1: some differ.
// Firely 3.7.0 puts an item without the element into a slice that requires it. Its authors fixed that after 3.7.0
// (ExistsDiscriminatorValidator, commit 1635547d of FirelyTeam/firely-validator-api), so those checks are left out.
const int ProfilesPerPackage = 100;
var most = int.Parse(args[0], CultureInfo.InvariantCulture);
var slicings = Bound.Slicings().ToList();
var parser = new FhirJsonDeserializer();
// Each package caches its own copy of the core profiles: validators sharing one copy break each other's schema loading.
var core = ZipSource.CreateValidationSource();
core.Prepare();
long checks = 0, differ = 0, valid = 0, leftOut = 0;

Parallel.ForEach(Enumerable.Range(0, slicings.Count).Chunk(ProfilesPerPackage), package =>
{
    static string Url(int s) => $"http://example.org/StructureDefinition/sliced-{s}";
    var profiles = package.Select(s => parser.Deserialize<StructureDefinition>(Bound.Profile(Url(s), Form.Differential, Bound.Elements(slicings[s]))));
    var source = new SnapshotSource(new CachedResolver(new MultiResolver(new CachedResolver(core), new InMemoryResourceResolver([.. profiles]))));
    var validator = new Validator(source, new LocalTerminologyService(source));
    foreach (var s in package)
    {
        foreach (var contacts in Bound.Arrays(slicings[s].OnSystem, slicings[s].OnPeriod, most))
        {
            if (contacts.Any(c => !c.HasPeriod && slicings[s].Slices.Any(slice => slice.HasPeriod == true && (slice.System ?? c.System) == c.System)))
            {
                Interlocked.Increment(ref leftOut);
                continue;
            }

            var json = Bound.Patient(contacts, Url(s));
            var outcome = validator.Validate(parser.Deserialize<Patient>(json), Url(s));
            var expected = Oracle.Broken(slicings[s], contacts);
            Interlocked.Increment(ref checks);
            Interlocked.Add(ref valid, outcome.Success ? 1 : 0);
            if (outcome.Success != (expected.Count == 0) && Interlocked.Increment(ref differ) <= 5)
            {
                Console.WriteLine($"DIFFERS {slicings[s].Rules} {slicings[s].Ordered} {string.Join(", ", slicings[s].Slices)}\n        {json}\n        oracle {string.Join("; ", expected)}\n        Firely {string.Join("; ", outcome.Issue.Select(issue => issue.Details?.Text))}");
            }
        }
    }
});

Console.WriteLine($"{(differ == 0 ? "AGREE" : $"DIFFER {differ}")}: {checks} checks, {valid} valid according to Firely, {leftOut} left out");
return differ == 0 ? 0 : 1;
