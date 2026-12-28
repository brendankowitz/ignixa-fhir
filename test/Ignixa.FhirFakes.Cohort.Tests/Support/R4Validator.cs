// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Ignixa.Validation;
using Ignixa.Validation.Abstractions;
using Ignixa.Validation.Schema;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// Validates one compact JSON resource against the FHIR R4 core StructureDefinition of its type, its invariants and required
/// bindings included, and returns its Error and Fatal issues as text. Shared, since
/// the schema provider and resolver are expensive to build and safe to reuse.
/// </summary>
internal static class R4Validator
{
    private static readonly R4CoreSchemaProvider SchemaProvider = new();
    private static readonly CachedValidationSchemaResolver Resolver = new(new StructureDefinitionSchemaResolver(SchemaProvider));

    // Invariants need Full depth, which also reports a code outside a value set that is only preferred or extensible as an
    // error, though R4 allows one there; Spec depth holds codes to required bindings alone. So codes are checked at Spec and
    // everything else at Full.
    private static readonly ValidationSettings[] Settings =
        [new() { Depth = ValidationDepth.Full, SkipTerminologyValidation = true }, new() { Depth = ValidationDepth.Spec }];

    public static IReadOnlyList<string> Errors(ReadOnlyMemory<byte> resourceJson)
    {
        ResourceJsonNode resource = JsonSourceNodeFactory.Parse(resourceJson);
        string resourceType = resource.ResourceType;
        var schema = Resolver.GetSchema($"http://hl7.org/fhir/StructureDefinition/{resourceType}")
            ?? throw new InvalidOperationException($"No R4 schema for resource type '{resourceType}'.");

        IElement element = JsonNodeSourceNode.Create(((IMutableJsonNode)resource).MutableNode).ToElement(SchemaProvider);

        return
        [
            .. Settings.SelectMany(settings => schema.Validate(element, settings).Issues)
                .Where(issue => issue.Severity is IssueSeverity.Error or IssueSeverity.Fatal)
                .Select(issue => $"{resourceType} [{issue.Severity}] {issue.Path}: {issue.Message}")
                .Distinct(StringComparer.Ordinal),
        ];
    }
}
