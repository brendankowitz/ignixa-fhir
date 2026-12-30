// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation.All rights reserved.
// Licensed under the MIT License (MIT).See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using EnsureThat;
using Ignixa.Abstractions;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification;

namespace Ignixa.Search.Indexing;

/// <summary>
/// Provides a type and ID for FHIRPath <c>resolve()</c> during indexing without fetching the referenced resource.
/// </summary>
public class LightweightReferenceToElementResolver : IReferenceToElementResolver
{
    private readonly IReferenceSearchValueParser _referenceParser;
    private readonly IFhirSchemaProvider _schemaProvider;

    public LightweightReferenceToElementResolver(
        IReferenceSearchValueParser referenceParser,
        IFhirSchemaProvider schemaProvider)
    {
        EnsureArg.IsNotNull(referenceParser, nameof(referenceParser));
        EnsureArg.IsNotNull(schemaProvider, nameof(schemaProvider));

        _referenceParser = referenceParser;
        _schemaProvider = schemaProvider;
    }

    public IElement Resolve(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        ReferenceSearchValue parsed = _referenceParser.Parse(reference);

        if (parsed == null || string.IsNullOrWhiteSpace(parsed.ResourceType))
        {
            return null;
        }

        return new ResourceJsonNode
        {
            ResourceType = parsed.ResourceType,
            Id = parsed.ResourceId,
        }.ToElement(_schemaProvider);
    }
}
