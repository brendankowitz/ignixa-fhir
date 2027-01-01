using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace Ignixa.PatchListOperationsVerifier;

/// <summary>A list in a Patient, and how its items are written in FHIR JSON.</summary>
internal sealed record Field(string Parent, string Name, bool IsPrimitive)
{
    internal static readonly Field Telecom = new("Patient", "telecom", IsPrimitive: false);
    internal static readonly Field Given = new("Patient.name[0]", "given", IsPrimitive: true);

    private const string ExtensionUrl = "http://example.org/note";

    internal string Path => $"{Parent}.{Name}";

    internal JsonObject Patient(ImmutableList<Item> items)
    {
        var patient = new JsonObject { ["resourceType"] = "Patient", ["id"] = "p1" };
        var owner = patient;
        if (IsPrimitive)
        {
            owner = new JsonObject { ["family"] = "F" };
            patient["name"] = new JsonArray(owner);
        }

        if (items.Count > 0)
        {
            owner[Name] = new JsonArray([.. items.Select(item => IsPrimitive ? (JsonNode)item.Value : ContactPoint(item.Value))]);
        }

        if (items.Any(item => item.Extension != null))
        {
            owner["_" + Name] = new JsonArray([.. items.Select(item => item.Extension == null ? null : Extension(item.Extension))]);
        }

        return patient;
    }

    /// <summary>Reads the list back. A null list means that the Patient holds something that no list of items explains.</summary>
    internal (ImmutableList<Item>? Items, bool EmptyArray) Read(JsonObject patient)
    {
        var owner = IsPrimitive ? patient["name"] is JsonArray { Count: 1 } names ? names[0] as JsonObject : null : patient;
        if (owner == null)
        {
            return (null, false);
        }

        var values = owner[Name] as JsonArray ?? [];
        var extensions = owner["_" + Name] as JsonArray ?? [];
        var items = Enumerable.Range(0, Math.Max(values.Count, extensions.Count))
            .Select(index => new Item(
                Value(index < values.Count ? values[index] : null),
                (index < extensions.Count ? extensions[index] : null)?["extension"]?[0]?["valueString"]?.GetValue<string>()))
            .ToImmutableList();

        // Compare the whole Patient, so that a stray property or a damaged element is never read as a correct list.
        var rebuilt = Patient(items);
        var emptyArray = owner[Name] is JsonArray { Count: 0 };
        var copy = (JsonObject)patient.DeepClone();
        copy.Remove("meta");
        var copyOwner = IsPrimitive ? (JsonObject)copy["name"]![0]! : copy;
        if (emptyArray)
        {
            copyOwner.Remove(Name);
        }

        if (copyOwner["_" + Name] is JsonArray all && all.All(entry => entry == null))
        {
            copyOwner.Remove("_" + Name);
        }
        else if (copyOwner["_" + Name] is JsonArray shorter)
        {
            while (shorter.Count < items.Count)
            {
                shorter.Add((JsonNode?)null);
            }
        }

        return (JsonNode.DeepEquals(copy, rebuilt) ? items : null, emptyArray);
    }

    internal JsonObject Parameter(Operation operation)
    {
        var item = $"{Path}[{operation.Index}]";
        JsonObject[] parts = operation.Kind switch
        {
            Kind.Add => [Text("path", Parent), Text("name", Name), NewValue(operation)],
            Kind.Insert => [Text("path", Path), Integer("index", operation.Index), NewValue(operation)],
            Kind.Delete => [Text("path", item)],
            Kind.Replace => [Text("path", item), NewValue(operation)],
            Kind.Move => [Text("path", Path), Integer("source", operation.Index), Integer("destination", operation.Destination)],
            Kind.MovePathToList => [Text("source", item), Text("destination", Path)],
            _ => [Text("source", item), Text("destination", $"{Path}[{operation.Destination}]")]
        };
        var type = operation.Kind is Kind.MovePathToList or Kind.MovePathToIndex
            ? "move"
            : operation.Kind switch
            {
                Kind.Add => "add",
                Kind.Insert => "insert",
                Kind.Delete => "delete",
                Kind.Replace => "replace",
                _ => "move"
            };
        return new JsonObject
        {
            ["name"] = "operation",
            ["part"] = new JsonArray([new JsonObject { ["name"] = "type", ["valueCode"] = type }, .. parts])
        };
    }

    private JsonObject NewValue(Operation operation) => IsPrimitive
        ? Text("value", operation.Value)
        : new JsonObject { ["name"] = "value", ["valueContactPoint"] = ContactPoint(operation.Value) };

    private string Value(JsonNode? node) =>
        (IsPrimitive ? node : (node as JsonObject)?["value"])?.GetValue<string>() ?? "null";

    private static JsonObject Text(string name, string value) => new() { ["name"] = name, ["valueString"] = value };

    private static JsonObject Integer(string name, int value) => new() { ["name"] = name, ["valueInteger"] = value };

    private static JsonObject ContactPoint(string value) => new() { ["system"] = "phone", ["value"] = value };

    private static JsonObject Extension(string value) => new()
    {
        ["extension"] = new JsonArray(new JsonObject { ["url"] = ExtensionUrl, ["valueString"] = value })
    };
}
