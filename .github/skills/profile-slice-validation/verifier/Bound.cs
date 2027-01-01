using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ignixa.ProfileSliceValidationVerifier;

/// <summary>Every slicing and every telecom array that the check covers, and their FHIR JSON.</summary>
internal static class Bound
{
    private const int MostSlices = 2;

    private static readonly (int Min, int? Max)[] Cardinalities =
        [(0, null), (1, null), (0, 0), (0, 1), (1, 1), (0, 2), (2, 2)];

    // R4 says that openAtEnd requires the slices to be ordered, so unordered openAtEnd is not a valid slicing.
    private static readonly (string Rules, bool Ordered)[] Modes =
        [("open", false), ("open", true), ("closed", false), ("closed", true), ("openAtEnd", true)];

    private static readonly (string?, bool?)[][] Kinds =
    [
        [("phone", null), ("email", null)],
        [(null, true), (null, false)],
        [("phone", true), ("phone", false), ("email", true), ("email", false)],
    ];

    public static IEnumerable<Slicing> Slicings() =>
        from kind in Kinds
        from keys in Arrangements(kind)
        from cardinalities in Tuples(Cardinalities, keys.Count)
        from mode in Modes
        select new Slicing(mode.Rules, mode.Ordered,
            [.. keys.Zip(cardinalities, (key, range) => new Slice(key.Item1, key.Item2, range.Min, range.Max))]);

    /// <summary>Only the parts that the slicing looks at vary; the rest could not change the answer.</summary>
    public static IEnumerable<IReadOnlyList<Contact>> Arrays(bool onSystem, bool onPeriod, int most)
    {
        string[] systems = onSystem ? ["phone", "email", "url"] : ["phone"];
        bool[] periods = onPeriod ? [true, false] : [false];
        Contact[] items = [.. from system in systems from period in periods select new Contact(system, period)];
        return Enumerable.Range(0, most + 1).SelectMany(length => Tuples(items, length));
    }

    /// <summary>The slicing of <c>Patient.telecom</c>, then each slice followed by its own children, as FHIR orders them.</summary>
    public static JsonArray Elements(Slicing slicing)
    {
        var discriminators = new JsonArray();
        if (slicing.OnSystem)
        {
            discriminators.Add(new JsonObject { ["type"] = "value", ["path"] = "system" });
        }

        if (slicing.OnPeriod)
        {
            discriminators.Add(new JsonObject { ["type"] = "exists", ["path"] = "period" });
        }

        var elements = new JsonArray(new JsonObject
        {
            ["id"] = "Patient.telecom",
            ["path"] = "Patient.telecom",
            ["slicing"] = new JsonObject
            {
                ["discriminator"] = discriminators, ["ordered"] = slicing.Ordered, ["rules"] = slicing.Rules,
            },
            ["min"] = 0,
            ["max"] = "*",
            ["type"] = Type("ContactPoint"),
        });
        foreach (var slice in slicing.Slices)
        {
            var id = $"Patient.telecom:{slice.Name}";
            elements.Add(new JsonObject
            {
                ["id"] = id, ["path"] = "Patient.telecom", ["sliceName"] = slice.Name,
                ["min"] = slice.Min, ["max"] = slice.Max?.ToString(CultureInfo.InvariantCulture) ?? "*",
                ["type"] = Type("ContactPoint"),
            });
            if (slice.System is { } system)
            {
                elements.Add(new JsonObject
                {
                    ["id"] = $"{id}.system", ["path"] = "Patient.telecom.system", ["min"] = 1, ["max"] = "1",
                    ["type"] = Type("code"), ["fixedCode"] = system,
                });
            }

            if (slice.HasPeriod is { } hasPeriod)
            {
                elements.Add(new JsonObject
                {
                    ["id"] = $"{id}.period", ["path"] = "Patient.telecom.period",
                    ["min"] = hasPeriod ? 1 : 0, ["max"] = hasPeriod ? "1" : "0", ["type"] = Type("Period"),
                });
            }
        }

        return elements;
    }

    /// <summary>A profile on Patient with <paramref name="elements"/> as its <c>differential</c> or its <c>snapshot</c>.</summary>
    public static string Profile(string url, Form form, JsonArray elements) => new JsonObject
    {
        ["resourceType"] = "StructureDefinition",
        ["id"] = url[(url.LastIndexOf('/') + 1)..],
        ["url"] = url,
        ["name"] = "SlicedPatient",
        ["status"] = "draft",
        ["fhirVersion"] = "4.0.1",
        ["kind"] = "resource",
        ["abstract"] = false,
        ["type"] = "Patient",
        ["baseDefinition"] = "http://hl7.org/fhir/StructureDefinition/Patient",
        ["derivation"] = "constraint",
        [form == Form.Snapshot ? "snapshot" : "differential"] = new JsonObject { ["element"] = elements },
    }.ToJsonString();

    /// <summary>FHIR has no empty arrays, so a patient without contacts has no <c>telecom</c>.</summary>
    public static string Patient(IReadOnlyList<Contact> contacts, string url)
    {
        var items = contacts.Select((contact, i) =>
            $$"""{"system":"{{contact.System}}","value":"v{{i}}"{{(contact.HasPeriod ? ",\"period\":{\"start\":\"2020-01-01\"}" : "")}}}""");
        var telecom = contacts.Count == 0 ? "" : $",\"telecom\":[{string.Join(',', items)}]";
        return $$"""{"resourceType":"Patient","id":"p","meta":{"profile":[{{JsonSerializer.Serialize(url)}}]}{{telecom}}}""";
    }

    private static JsonArray Type(string code) => new(new JsonObject { ["code"] = code });

    /// <summary>One slice, or two different ones in either order.</summary>
    private static IEnumerable<IReadOnlyList<T>> Arrangements<T>(T[] keys)
        => Enumerable.Range(1, MostSlices).SelectMany(length => Tuples(keys, length))
            .Where(tuple => tuple.Distinct().Count() == tuple.Count);

    private static IEnumerable<IReadOnlyList<T>> Tuples<T>(IReadOnlyList<T> values, int length)
        => length == 0
            ? [[]]
            : Tuples(values, length - 1).SelectMany(head => values.Select(value => (IReadOnlyList<T>)[.. head, value]));
}
