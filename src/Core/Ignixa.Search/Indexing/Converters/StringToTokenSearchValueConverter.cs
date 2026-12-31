// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation.All rights reserved.
// Licensed under the MIT License (MIT).See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Abstractions;

namespace Ignixa.Search.Indexing.Converters;

/// <summary>
/// A converter used to convert from <see cref="string"/> to a list of <see cref="TokenSearchValue"/>.
/// </summary>
public class StringToTokenSearchValueConverter : FhirElementToSearchValueConverter<TokenSearchValue>
{
    public StringToTokenSearchValueConverter()
        : base("string", "System.String")
    {
    }

    protected override IEnumerable<ISearchValue> Convert(IElement value)
    {
        if (value?.Value is string stringValue && !string.IsNullOrWhiteSpace(stringValue))
            yield return new TokenSearchValue(null, stringValue, null);
    }
}
