// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Run-relative paths (forward slashes) of everything a run writes. Parts are grouped by FHIR resource type for
/// <c>$import</c>, with the kind visible in the path: <c>&lt;ResourceType&gt;/&lt;kind&gt;/s&lt;shard&gt;-p&lt;part&gt;.ndjson</c>.
/// Shard numbers are zero-padded to six digits and part numbers to four, so paths sort in shard then part order
/// up to those widths.
/// </summary>
public static partial class RunLayout
{
    /// <summary>The run plan, at the run root.</summary>
    public const string PlanFile = "plan.json";

    /// <summary>
    /// The <c>$import</c> Parameters resource listing every part, at the run root. A run with too many parts for one request has
    /// numbered ones instead (<see cref="NumberedImportManifestPath"/>).
    /// </summary>
    public const string ImportManifestFile = ImportManifestPrefix + ".json";

    /// <summary>The path prefix every import manifest shares, for listing them; <see cref="IsImportManifest"/> tells them from other files.</summary>
    internal const string ImportManifestPrefix = "import-manifest";

    /// <summary>
    /// The run's model as every shard of it was generated, at the run root: the merged base model (every model layer, the
    /// cli layer included), the overlays and, with overlays, the cli layer re-applied over them, so a run made from flags can
    /// be explained without them. Every shard of a run writes the same bytes.
    /// </summary>
    public const string EffectiveModelFile = "effective-model.json";

    /// <summary>The path prefix shared by every shard manifest (and nothing else), for listing them.</summary>
    public const string ManifestPrefix = ManifestDirectory + "/";

    private const string ManifestDirectory = "_manifests";
    private const string LedgerDirectory = "_ledger";
    private const string LedgerExtension = ".ledger.jsonl";
    private const string NdjsonExtension = ".ndjson";
    private const string GzipExtension = ".gz";

    /// <summary>
    /// Returns the path of part <paramref name="part"/> of <paramref name="kind"/> in shard <paramref name="shard"/>,
    /// e.g. <c>Observation/lab-observation/s000012-p0003.ndjson</c>; <paramref name="compressed"/> appends <c>.gz</c>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="shard"/> or <paramref name="part"/> is negative.</exception>
    public static string PartPath(ResourceKind kind, int shard, int part, bool compressed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(part);
        string path = string.Create(CultureInfo.InvariantCulture, $"{PartPrefix(kind, shard)}p{part:D4}{NdjsonExtension}");
        return compressed ? path + GzipExtension : path;
    }

    /// <summary>
    /// Returns the path prefix shared by every part of <paramref name="kind"/> in shard <paramref name="shard"/> (and by
    /// no other shard's parts), e.g. <c>Observation/lab-observation/s000012-</c>, for listing a shard's parts.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="shard"/> is negative.</exception>
    public static string PartPrefix(ResourceKind kind, int shard)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(shard);
        return string.Create(CultureInfo.InvariantCulture, $"{KindPrefix(kind)}s{shard:D6}-");
    }

    /// <summary>
    /// Returns the path prefix shared by every part of <paramref name="kind"/> in every shard (and by no other kind's
    /// parts), e.g. <c>Observation/lab-observation/</c>.
    /// </summary>
    public static string KindPrefix(ResourceKind kind)
    {
        ResourceKindInfo info = ResourceKinds.Get(kind);
        return $"{info.ResourceType}/{info.PathSegment}/";
    }

    /// <summary>
    /// Returns the path of import manifest <paramref name="number"/> (from 1) of a run whose inputs are split over several, e.g.
    /// <c>import-manifest-0001.json</c>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="number"/> is less than 1.</exception>
    public static string NumberedImportManifestPath(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        return string.Create(CultureInfo.InvariantCulture, $"{ImportManifestPrefix}-{number:D4}.json");
    }

    /// <summary>Whether <paramref name="path"/> is <see cref="ImportManifestFile"/> or a <see cref="NumberedImportManifestPath"/>.</summary>
    internal static bool IsImportManifest(string path) => ImportManifestPattern().IsMatch(path);

    /// <summary>
    /// Returns the path of shard <paramref name="shard"/>'s manifest, e.g. <c>_manifests/shard-000012.json</c>. A shard
    /// is complete if and only if its manifest exists.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="shard"/> is negative.</exception>
    public static string ManifestPath(int shard)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(shard);
        return string.Create(CultureInfo.InvariantCulture, $"{ManifestDirectory}/shard-{shard:D6}.json");
    }

    /// <summary>
    /// Returns the path of shard <paramref name="shard"/>'s optional fault ledger, e.g.
    /// <c>_ledger/shard-000012.ledger.jsonl</c>: one JSON object per line, <c>{"kind":…,"id":…,"fault":…}</c>, one line per
    /// fault in emission order. The extension is deliberately not <c>.ndjson</c>, so a corpus reader given the run
    /// directory (<c>learn</c>, <c>verify</c>) never takes ledger lines for resources. A ledger is committed before its
    /// shard's manifest and removed when the shard is regenerated, so beside a manifest it always describes that manifest's
    /// output; it was cut short by its line cap exactly when it holds fewer lines than the manifest's fault counts sum to.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="shard"/> is negative.</exception>
    public static string LedgerPath(int shard)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(shard);
        return string.Create(CultureInfo.InvariantCulture, $"{LedgerDirectory}/shard-{shard:D6}{LedgerExtension}");
    }

    [GeneratedRegex(@"\A" + ImportManifestPrefix + @"(-[0-9]{4,})?\.json\z")]
    private static partial Regex ImportManifestPattern();
}
