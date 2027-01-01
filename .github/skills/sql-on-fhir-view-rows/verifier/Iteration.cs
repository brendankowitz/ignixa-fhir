namespace Ignixa.SqlOnFhirViewRowsVerifier;

internal enum Iteration
{
    None,
    ForEachItem,
    ForEachCode,
    ForEachOrNullItem,
    ForEachOrNullCode,
    RepeatItem,
}
