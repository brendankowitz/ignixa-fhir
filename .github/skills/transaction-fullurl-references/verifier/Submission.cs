using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ignixa.TransactionFullUrlReferencesVerifier;

/// <summary>Builds the resources and bundle entries, and reads the link back out of a stored referrer.</summary>
internal static partial class Submission
{
    internal const string TagSystem = "http://example.org/transaction-fullurl";
    private const string SourceBase = "http://source.example/fhir/";

    internal static JsonObject TargetEntry(Case test, string tag, string key, string fullUrl)
    {
        var criteria = $"identifier={TagSystem}|{tag}";
        var resource = Tagged("Patient", tag, key);
        switch (test.Target)
        {
            case "post":
                return Entry("POST", "Patient", fullUrl, resource);
            case "post-none-exist" or "post-exists":
                var create = Entry("POST", "Patient", fullUrl, resource);
                create["request"]!["ifNoneExist"] = criteria;
                return create;
            case "put":
                var id = Guid.NewGuid().ToString();
                resource["id"] = id;
                return Entry("PUT", $"Patient/{id}", fullUrl, resource);
            default:
                resource.Remove("id");
                return Entry("PUT", $"Patient?{criteria}", fullUrl, resource);
        }
    }

    internal static JsonObject ReferrerEntry(Case test, string tag, string link, string id)
    {
        var fullUrl = FullUrl(test.Spelling, "Observation", id);
        if (test.Referrer == "patch")
        {
            return Entry("PATCH", $"Observation/{id}", fullUrl, JsonNode.Parse($$"""
                {"resourceType":"Parameters","parameter":[{"name":"operation","part":[
                  {"name":"type","valueCode":"add"},{"name":"path","valueString":"Observation"},
                  {"name":"name","valueString":"subject"},{"name":"value","valueReference":{"reference":"{{link}}"} }]}]}
                """)!.AsObject());
        }

        var resource = Observation(tag, id);
        switch (test.Place)
        {
            case "subject":
                resource["subject"] = Reference(link);
                break;
            case "contained":
                resource["contained"] = new JsonArray(new JsonObject
                {
                    ["resourceType"] = "Specimen",
                    ["id"] = "s",
                    ["subject"] = Reference(link)
                });
                resource["specimen"] = Reference("#s");
                break;
            case "narrative":
                resource["text"] = new JsonObject
                {
                    ["status"] = "generated",
                    ["div"] = $"<div xmlns=\"http://www.w3.org/1999/xhtml\"><a href=\"{link}\">patient</a></div>"
                };
                break;
            default:
                var (property, value) = test.Place switch
                {
                    "extension" => ("valueReference", (JsonNode)Reference(link)),
                    "uri" => ("valueUri", JsonValue.Create(link)),
                    "attachment-url" => ("valueAttachment", new JsonObject { ["url"] = link }),
                    "canonical" => ("valueCanonical", JsonValue.Create(link)),
                    _ => throw new InvalidOperationException($"Unknown place {test.Place}.")
                };
                resource["extension"] = new JsonArray(new JsonObject { ["url"] = "http://example.org/link", [property] = value });
                break;
        }

        return test.Referrer == "post"
            ? Entry("POST", "Observation", fullUrl, resource)
            : Entry("PUT", $"Observation/{id}", fullUrl, resource);
    }

    internal static string? LinkIn(JsonNode resource, string place) => place switch
    {
        "subject" => resource["subject"]?["reference"]?.GetValue<string>(),
        "contained" => resource["contained"]?[0]?["subject"]?["reference"]?.GetValue<string>(),
        "extension" => resource["extension"]?[0]?["valueReference"]?["reference"]?.GetValue<string>(),
        "uri" => resource["extension"]?[0]?["valueUri"]?.GetValue<string>(),
        "attachment-url" => resource["extension"]?[0]?["valueAttachment"]?["url"]?.GetValue<string>(),
        "canonical" => resource["extension"]?[0]?["valueCanonical"]?.GetValue<string>(),
        "narrative" => Href().Match(resource["text"]?["div"]?.GetValue<string>() ?? "") is { Success: true } match
            ? match.Groups[1].Value
            : null,
        "cycle" => resource["hasMember"]?[0]?["reference"]?.GetValue<string>(),
        _ => throw new InvalidOperationException($"Unknown place {place}.")
    };

    internal static string FullUrl(string spelling, string type, string key) => spelling switch
    {
        "uuid" => $"urn:uuid:{key}",
        "oid" => $"urn:oid:2.25.{new BigInteger(Guid.Parse(key).ToByteArray(), isUnsigned: true)}",
        _ => $"{SourceBase}{type}/{key}"
    };

    internal static JsonObject Observation(string tag, string id)
    {
        var resource = Tagged("Observation", tag, id);
        resource["status"] = "final";
        resource["code"] = new JsonObject { ["text"] = "synthetic" };
        return resource;
    }

    internal static JsonObject Tagged(string type, string tag, string id) => new()
    {
        ["resourceType"] = type,
        ["id"] = id,
        ["identifier"] = new JsonArray(new JsonObject { ["system"] = TagSystem, ["value"] = tag })
    };

    internal static JsonObject Reference(string link) => new() { ["reference"] = link };

    internal static JsonObject Entry(string method, string url, string fullUrl, JsonObject resource) => new()
    {
        ["fullUrl"] = fullUrl,
        ["resource"] = resource,
        ["request"] = new JsonObject { ["method"] = method, ["url"] = url }
    };

    internal static JsonObject Bundle(JsonObject[] entries) => new()
    {
        ["resourceType"] = "Bundle",
        ["type"] = "transaction",
        ["entry"] = new JsonArray([.. entries])
    };

    [GeneratedRegex("href=\"([^\"]*)\"")]
    private static partial Regex Href();
}
