// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Verification;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Ignixa.Validation;
using Ignixa.Validation.Abstractions;
using Ignixa.Validation.Schema;

namespace Ignixa.FhirFakes.Cohort.Cli.Verification;

/// <summary>
/// Validates a deterministic sample of a corpus against the FHIR R4 core StructureDefinition of each record's type, its
/// invariants and required bindings included, and counts the Error and Fatal issues per group: the directory of the record's
/// source, which in a run is <c>&lt;ResourceType&gt;/&lt;kind&gt;</c>. The sample is the first
/// <see cref="FirstPerGroup"/> records of each group and every <see cref="EveryNth"/>th after, in reading order, so it
/// depends only on the corpus. Not thread-safe.
/// </summary>
internal sealed class SampledR4Validator
{
    /// <summary>Records validated at the start of every group.</summary>
    public const int FirstPerGroup = 5;

    /// <summary>After the first records, one record in this many is validated.</summary>
    public const int EveryNth = 500;

    // Issues quoted per group in the check's note; the count covers them all.
    private const int QuotedIssues = 3;

    // Building the schemas is expensive, and the provider and resolver are safe to reuse.
    private static readonly R4CoreSchemaProvider SchemaProvider = new();
    private static readonly CachedValidationSchemaResolver Resolver = new(new StructureDefinitionSchemaResolver(SchemaProvider));

    // Invariants need Full depth, which also reports a code outside a value set that is only preferred or extensible as an
    // error, though R4 allows one there; Spec depth holds codes to required bindings alone. So codes are checked at Spec and
    // everything else at Full.
    private static readonly ValidationSettings[] Settings =
        [new() { Depth = ValidationDepth.Full, SkipTerminologyValidation = true }, new() { Depth = ValidationDepth.Spec }];

    private readonly SortedDictionary<string, GroupTally> _groups = new(StringComparer.Ordinal);

    /// <summary>Validates <paramref name="record"/> when it falls in the sample; its bytes are read only during the call.</summary>
    /// <param name="record">A record that parsed as a FHIR resource (the learner checks that first).</param>
    public void Observe(CorpusRecord record)
    {
        string group = GroupOf(record.SourceName);
        if (!_groups.TryGetValue(group, out GroupTally? tally))
        {
            tally = new GroupTally();
            _groups.Add(group, tally);
        }

        long index = tally.Records++;
        if (index >= FirstPerGroup && index % EveryNth != 0)
        {
            return;
        }

        tally.Validated++;
        foreach (string issue in Errors(record.Json))
        {
            tally.Errors++;
            if (tally.Issues.Count < QuotedIssues)
            {
                tally.Issues.Add(string.Create(CultureInfo.InvariantCulture, $"{record.SourceName}:{record.LineNumber}: {issue}"));
            }
        }
    }

    /// <summary>One <see cref="VerificationThresholds.R4ErrorsName"/> check per group, in ordinal order of group.</summary>
    public IEnumerable<VerificationCheck> Checks(double threshold) => _groups.Select(group => VerificationCheck.Compare(
        VerificationThresholds.R4ErrorsName,
        group.Key,
        group.Value.Errors,
        threshold,
        string.Join(
            "; ",
            [string.Create(CultureInfo.InvariantCulture, $"{group.Value.Validated} of {group.Value.Records} records validated"), .. group.Value.Issues])));

    // A record's directory within the corpus, or its file name when it has none.
    private static string GroupOf(string sourceName)
    {
        int slash = sourceName.LastIndexOf('/');
        return slash > 0 ? sourceName[..slash] : sourceName;
    }

    // The record's Error and Fatal issues. A record that is not an R4 resource at all (a type R4 does not define, a body
    // the parser rejects) is one error of its own, so the report fails at its location instead of the run crashing.
    private static IReadOnlyList<string> Errors(ReadOnlyMemory<byte> resourceJson)
    {
        ResourceJsonNode resource;
        try
        {
            resource = JsonSourceNodeFactory.Parse(resourceJson);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // The parser's documented failures: JsonException for a body it cannot read as a resource, and
            // InvalidOperationException for one that reads as null. Anything else is a defect and propagates.
            return [$"not parsable as an R4 resource ({exception.GetType().Name})"];
        }

        string resourceType = resource.ResourceType;
        if (Resolver.GetSchema($"http://hl7.org/fhir/StructureDefinition/{resourceType}") is not { } schema)
        {
            return [$"no R4 StructureDefinition for '{resourceType}'"];
        }

        IElement element = JsonNodeSourceNode.Create(((IMutableJsonNode)resource).MutableNode).ToElement(SchemaProvider);
        return
        [
            .. Settings.SelectMany(settings => schema.Validate(element, settings).Issues)
                .Where(issue => issue.Severity is IssueSeverity.Error or IssueSeverity.Fatal)
                .Select(issue => $"{resourceType} [{issue.Severity}] {issue.Path}: {issue.Message}")
                .Distinct(StringComparer.Ordinal),
        ];
    }

    private sealed class GroupTally
    {
        public long Records { get; set; }

        public long Validated { get; set; }

        public long Errors { get; set; }

        public List<string> Issues { get; } = [];
    }
}
