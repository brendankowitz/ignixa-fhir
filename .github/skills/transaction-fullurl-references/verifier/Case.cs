namespace Ignixa.TransactionFullUrlReferencesVerifier;

/// <summary>One transaction: a referrer (Observation) with one link to a target (Patient) in the same bundle.</summary>
/// <param name="Spelling">How the link names the target's fullUrl.</param>
/// <param name="Target">The interaction that writes the target.</param>
/// <param name="Referrer">The interaction that writes the referrer.</param>
/// <param name="Place">The element that holds the link.</param>
/// <param name="TargetFirst">Entry order.</param>
internal sealed record Case(string Spelling, string Target, string Referrer, string Place, bool TargetFirst)
{
    internal static readonly string[] Spellings = ["uuid", "oid", "url", "relative"];

    private static readonly string[] Creates = ["post", "post-none-exist", "post-exists"];
    private static readonly string[] Updates = ["put", "conditional-put-none", "conditional-put-one"];
    private static readonly string[] ReferencePlaces = ["subject", "contained", "extension"];
    private static readonly string[] OtherPlaces = ["uri", "attachment-url", "narrative", "canonical"];

    /// <summary>
    /// Whether the server may refuse this transaction. The repository documents that it refuses a UUID link to a
    /// conditional update, and R4 defines url values as directly accessible, which a urn: is not.
    /// </summary>
    internal bool MayReject => Target.StartsWith("conditional-put", StringComparison.Ordinal) ||
        (Place == "attachment-url" && Spelling is ("uuid" or "oid"));

    internal bool TargetExistsBefore => Target is "post-exists" or "conditional-put-one";

    internal static IEnumerable<Case> All()
    {
        foreach (var spelling in Spellings)
        {
            // R4 leaves open how to map the fullUrl of an update; Ignixa documents it only for UUID aliases.
            foreach (var target in spelling == "uuid" ? [.. Creates, .. Updates] : Creates)
            {
                // Only a Reference is resolved relative to its entry's fullUrl.
                foreach (var place in spelling == "relative" ? ReferencePlaces : [.. ReferencePlaces, .. OtherPlaces])
                {
                    foreach (var referrer in place == "subject" ? new[] { "post", "put", "patch" } : ["post", "put"])
                    {
                        yield return new Case(spelling, target, referrer, place, TargetFirst: true);
                        yield return new Case(spelling, target, referrer, place, TargetFirst: false);
                    }
                }
            }
        }
    }

    public override string ToString() =>
        $"link={Place} spelled={Spelling} target={Target} referrer={Referrer} order={(TargetFirst ? "target,referrer" : "referrer,target")}";
}
