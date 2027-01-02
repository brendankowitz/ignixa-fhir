using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ignixa.TransactionFullUrlReferencesVerifier;

/// <summary>Submits one transaction, then compares what the server stored with FHIR's rule for links to a fullUrl.</summary>
internal sealed partial class Checker(Server server, Func<Task<string>> readVersions)
{
    internal int Accepted { get; private set; }

    internal int PermittedRejections { get; private set; }

    internal async Task<IReadOnlyList<Violation>> CheckAsync(Case test)
    {
        var tag = Guid.NewGuid().ToString();
        var targetKey = Guid.NewGuid().ToString();
        var referrerId = Guid.NewGuid().ToString();
        var targetUrl = Submission.FullUrl(test.Spelling, "Patient", targetKey);
        var link = test.Spelling == "relative" ? $"Patient/{targetKey}" : targetUrl;
        if (test.Spelling == "relative")
        {
            await PutAsync(Submission.Tagged("Patient", "a different patient that was already here", targetKey));
        }

        string? seededTarget = null;
        string? seededVersion = null;
        if (test.TargetExistsBefore)
        {
            var id = Guid.NewGuid().ToString();
            await PutAsync(Submission.Tagged("Patient", tag, id));
            seededTarget = $"Patient/{id}";
            if (test.Target == "post-exists")
            {
                var seed = await ReadIfStoredAsync(seededTarget);
                seededVersion = seed?["meta"]?["versionId"]?.GetValue<string>()
                    ?? throw new InvalidOperationException($"Could not read the original version of {seededTarget}.");
            }
        }

        if (test.Referrer == "patch")
        {
            await PutAsync(Submission.Observation(tag, referrerId));
        }

        var target = Submission.TargetEntry(test, tag, targetKey, targetUrl);
        var referrer = Submission.ReferrerEntry(test, tag, link, referrerId);
        var bundle = Submission.Bundle(test.TargetFirst ? [target, referrer] : [referrer, target]);
        var (status, body, partialWrite) = await SubmitAsync(bundle);
        if (status != 200)
        {
            return CheckRejection(test, status, body, partialWrite);
        }

        Accepted++;
        var expected = Written(body, test.TargetFirst ? 0 : 1, target);
        if (expected is null)
        {
            return [Report(test, "TargetMisreported", "missing or conflicting target identity")];
        }

        if (seededTarget != null && expected != seededTarget)
        {
            return [Report(test, "TargetMisreported", $"the response names {expected} instead of the existing {seededTarget}")];
        }

        if (await ReadIfStoredAsync(expected) is not { } storedTarget)
        {
            return [Report(test, "TargetMisreported", $"the response names {expected}, which does not exist")];
        }

        if (!HasIdentity(storedTarget, expected, "Patient", tag))
        {
            return [Report(test, "TargetMisreported", $"the response names {expected}, which is not the target")];
        }

        if (seededVersion != null && storedTarget["meta"]?["versionId"]?.GetValue<string>() != seededVersion)
        {
            return [Report(test, "TargetChanged", $"conditional POST did not preserve version {seededVersion} of {expected}")];
        }

        var referrerPosition = test.TargetFirst ? 1 : 0;
        var referrerReference = Written(body, referrerPosition, referrer);
        if (referrerReference is null)
        {
            return [Report(test, "ReferrerMisreported", "missing or conflicting referrer identity")];
        }

        if (await ReadIfStoredAsync(referrerReference) is not { } storedReferrer)
        {
            return [Report(test, "ReferrerMisreported", $"the response names {referrerReference}, which does not exist")];
        }

        if (!HasIdentity(storedReferrer, referrerReference, "Observation", tag))
        {
            return [Report(test, "ReferrerMisreported", $"the response names {referrerReference}, which is not the referrer")];
        }

        var stored = Submission.LinkIn(storedReferrer, test.Place);
        List<Violation> violations = [.. Judge(test.Spelling, test.Place, test.ToString(), link, stored, expected)];
        if (body?["entry"]?[referrerPosition]?["resource"] is { } returned && Submission.LinkIn(returned, test.Place) != stored)
        {
            violations.Add(Report(test, "ResponseDiffers", $"returned {Submission.LinkIn(returned, test.Place)}, stored {stored}"));
        }

        if (test.Place == "subject" && violations.Count == 0)
        {
            var id = referrerReference.Split('/')[1];
            var query = $"Observation?_id={id}&subject={expected}";
            var results = await SearchAsync(query);
            if (results.Count != 1 || !JsonNode.DeepEquals(results[0]?["resource"], storedReferrer))
            {
                violations.Add(Report(test, "NotIndexed", $"{query} did not return exactly the stored {referrerReference}"));
            }
        }

        return violations;
    }

    /// <summary>Three Observations, all created, each linking to the next.</summary>
    internal async Task<IReadOnlyList<Violation>> CheckCycleAsync(string spelling, int[] order)
    {
        var name = $"link=cycle spelled={spelling} order={string.Join(',', order)}";
        var tag = Guid.NewGuid().ToString();
        string[] keys = [Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), Guid.NewGuid().ToString()];
        string[] links = [.. keys.Select(key =>
            spelling == "relative" ? $"Observation/{key}" : Submission.FullUrl(spelling, "Observation", key))];
        var entries = order.Select(index =>
        {
            var resource = Submission.Observation(tag, keys[index]);
            // POST ignores the id, so the key also goes where the stored resource keeps it.
            resource["code"] = new JsonObject { ["text"] = keys[index] };
            resource["hasMember"] = new JsonArray(Submission.Reference(links[(index + 1) % 3]));
            return Submission.Entry("POST", "Observation", Submission.FullUrl(spelling, "Observation", keys[index]), resource);
        });
        var (status, body, partialWrite) = await SubmitAsync(Submission.Bundle([.. entries]));
        if (status is not (200 or (>= 400 and < 500)))
        {
            throw new InvalidOperationException($"{name}: unexpected status {status} {body?.ToJsonString()}");
        }

        List<Violation> violations = [];
        if (status != 200)
        {
            violations.Add(new(spelling, "cycle", "Rejected", name, $"{status} {body?.ToJsonString()}"));
            if (partialWrite)
            {
                violations.Add(new(spelling, "cycle", "PartialWrite", name, $"status {status}"));
            }

            return violations;
        }

        Accepted++;
        var written = new string[3];
        for (var position = 0; position < 3; position++)
        {
            if (Written(body, position) is not { } reference)
            {
                return [new(spelling, "cycle", "ReferrerMisreported", $"{name} source={order[position]}", $"entry {position} has a missing or conflicting Observation identity")];
            }

            written[order[position]] = reference;
        }

        for (var index = 0; index < 3; index++)
        {
            var source = $"{name} source={index}";
            if (await ReadIfStoredAsync(written[index]) is not { } resource)
            {
                violations.Add(new(spelling, "cycle", "ReferrerMisreported", source, $"the response names {written[index]}, which does not exist"));
                continue;
            }

            if (!HasIdentity(resource, written[index], "Observation", tag) || resource["code"]?["text"]?.GetValue<string>() != keys[index])
            {
                violations.Add(new(spelling, "cycle", "ReferrerMisreported", source, $"the response names {written[index]}, which another entry wrote"));
                continue;
            }

            var stored = Submission.LinkIn(resource, "cycle");
            violations.AddRange(Judge(spelling, "cycle", source, links[(index + 1) % 3], stored, written[(index + 1) % 3]));
        }

        return violations;
    }

    private async Task<(int Status, JsonNode? Body, bool PartialWrite)> SubmitAsync(JsonObject bundle)
    {
        var before = await readVersions();
        var (status, body) = await server.SendAsync(HttpMethod.Post, "", bundle);
        return (status, body, status is >= 400 and < 500 && before != await readVersions());
    }

    private IReadOnlyList<Violation> CheckRejection(Case test, int status, JsonNode? body, bool partialWrite)
    {
        if (status is < 400 or >= 500)
        {
            throw new InvalidOperationException($"{test}: unexpected status {status} {body?.ToJsonString()}");
        }

        List<Violation> violations = [];
        if (partialWrite)
        {
            violations.Add(Report(test, "PartialWrite", $"status {status}"));
        }

        if (test.MayReject)
        {
            PermittedRejections++;
        }
        else
        {
            violations.Add(Report(test, "Rejected", $"{status} {body?.ToJsonString()}"));
        }

        return violations;
    }

    private IEnumerable<Violation> Judge(string spelling, string place, string test, string sent, string? stored, string expected)
    {
        if (place == "canonical")
        {
            if (stored != sent)
            {
                yield return new(spelling, place, "CanonicalChanged", test, $"sent {sent}, stored {stored}");
            }

            yield break;
        }

        // The link may be stored in full. With one tenant, the server answers with and without /tenant/1.
        var ownBase = new[] { server.Base, server.Base.Replace("tenant/1/", "", StringComparison.Ordinal) }
            .FirstOrDefault(address => stored?.StartsWith(address, StringComparison.Ordinal) == true);
        var normalized = stored?[(ownBase?.Length ?? 0)..];
        if (normalized != expected)
        {
            var kind = stored != sent ? "WrongTarget" : spelling == "relative" && place != "cycle" ? "OtherResource" : "Unresolved";
            yield return new(spelling, place, kind, test, $"sent {sent}, stored {stored ?? "nothing"}, target is {expected}");
        }
    }

    private static Violation Report(Case test, string kind, string detail) =>
        new(test.Spelling, test.Place, kind, test.ToString(), detail);

    private static bool HasIdentity(JsonNode resource, string reference, string type, string tag) =>
        resource["resourceType"]?.GetValue<string>() == type && ResourceReference(resource) == reference &&
        resource["identifier"] is JsonArray identifiers &&
        identifiers.Any(id => id?["system"]?.GetValue<string>() == Submission.TagSystem && id?["value"]?.GetValue<string>() == tag);

    private static string? ResourceReference(JsonNode resource) =>
        resource["resourceType"]?.GetValue<string>() is { Length: > 0 } type &&
        resource["id"]?.GetValue<string>() is { Length: > 0 } id ? $"{type}/{id}" : null;

    private string? Written(JsonNode? response, int position, JsonObject? submitted = null)
    {
        if (response?["entry"] is not JsonArray entries || position >= entries.Count || entries[position] is not JsonObject entry)
        {
            return null;
        }

        // Every identity supplied must agree. Only a direct PUT or PATCH can identify a minimal response.
        var request = submitted?["request"];
        string? reference = request?["method"]?.GetValue<string>() is "PUT" or "PATCH" &&
            request["url"]?.GetValue<string>() is { } url && !url.Contains('?', StringComparison.Ordinal) ? url : null;
        if (entry["response"] is not JsonObject result)
        {
            return null;
        }

        if (result["location"]?.GetValue<string>() is { } location)
        {
            var origin = new Uri(server.Base).GetLeftPart(UriPartial.Authority) + "/";
            var path = location.StartsWith(origin, StringComparison.Ordinal) ? location[origin.Length..] : location;
            if (LocalLocation().Match(path) is not { Success: true } match)
            {
                return null;
            }

            var located = match.Groups[1].Value;
            if (reference != null && reference != located)
            {
                return null;
            }

            reference = located;
        }

        if (entry["resource"] is { } resource)
        {
            var embedded = ResourceReference(resource);
            return reference == null || reference == embedded ? embedded : null;
        }

        return reference;
    }

    [GeneratedRegex(@"\A/?(?:tenant/1/)?((?:Patient|Observation)/[A-Za-z0-9.-]{1,64})(?:/_history/[A-Za-z0-9.-]{1,64})?\z")]
    private static partial Regex LocalLocation();

    private async Task PutAsync(JsonObject resource)
    {
        var (status, body) = await server.SendAsync(HttpMethod.Put, $"{resource["resourceType"]}/{resource["id"]}", resource);
        if (status != 201)
        {
            throw new InvalidOperationException($"Preparing a resource failed: {status} {body?.ToJsonString()}");
        }
    }

    // Null when the server says the resource does not exist; any other failure to read it is no answer.
    private async Task<JsonNode?> ReadIfStoredAsync(string reference)
    {
        var (status, body) = await server.SendAsync(HttpMethod.Get, reference);
        return status switch
        {
            200 when body != null => body,
            404 or 410 => null,
            _ => throw new InvalidOperationException($"GET {reference} returned {status}."),
        };
    }

    private async Task<IReadOnlyList<JsonNode?>> SearchAsync(string query)
    {
        var (status, body) = await server.SendAsync(HttpMethod.Get, query);
        return status == 200
            ? [.. body?["entry"]?.AsArray() ?? []]
            : throw new InvalidOperationException($"GET {query} returned {status} {body?.ToJsonString()}");
    }
}
