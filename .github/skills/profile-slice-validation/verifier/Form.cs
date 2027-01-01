namespace Ignixa.ProfileSliceValidationVerifier;

/// <summary>What a profile ships: its own snapshot, or only a differential that the product must turn into one.</summary>
internal enum Form
{
    Snapshot,
    Differential,
}
