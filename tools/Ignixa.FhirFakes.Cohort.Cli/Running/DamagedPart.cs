// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Running;

/// <summary>
/// A part that is not as its shard's manifest records it: gone, or, for an uncompressed part, of another length. Contents are
/// not hashed, and a compressed part's length cannot be checked, since manifests record uncompressed bytes.
/// </summary>
/// <param name="Part">The part as recorded.</param>
/// <param name="Length">The length it has in the sink, or null when it is missing.</param>
internal sealed record DamagedPart(PartRecord Part, long? Length)
{
    /// <summary>Whether the part does not exist.</summary>
    public bool IsMissing => Length is null;

    /// <summary>Returns the first damaged part of <paramref name="manifest"/>, or null when every part is as recorded.</summary>
    public static async Task<DamagedPart?> FindAsync(IRunSink sink, ShardManifest manifest, CancellationToken cancellationToken)
    {
        foreach (PartRecord part in manifest.Parts)
        {
            long? length = await sink.GetLengthAsync(part.Path, cancellationToken);
            if (length is null || (!manifest.Compressed && length != part.Bytes))
            {
                return new DamagedPart(part, length);
            }
        }

        return null;
    }

    /// <summary>The part's path and what is wrong with it, to follow "lists".</summary>
    public string Describe() =>
        IsMissing ? $"{Part.Path}, which is missing" : $"{Part.Path} with {Part.Bytes} bytes, but the file holds {Length}";
}
