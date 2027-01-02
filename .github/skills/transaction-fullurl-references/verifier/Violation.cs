namespace Ignixa.TransactionFullUrlReferencesVerifier;

/// <summary>
/// Kinds: Unresolved (the link is stored as submitted), OtherResource (the same, and it names a different resource that
/// was already here), WrongTarget (it was changed to something else), NotIndexed (search by the resolved reference
/// misses the referrer), ResponseDiffers, TargetMisreported (the response names another resource as the target),
/// CanonicalChanged, Rejected (refused without need), PartialWrite (refused, but something was stored).
/// </summary>
internal sealed record Violation(string Spelling, string Place, string Kind, string Case, string Detail)
{
    internal string Key => $"{Kind} {Case}";
    internal string Group => $"{Spelling} {Place} {Kind}";
}
