// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One named model layer: an RFC 7396 merge patch applied over the layers before it.
/// </summary>
/// <param name="Name">Names the layer in error messages (for example <c>default</c>, an overlay name or <c>cli</c>).</param>
/// <param name="Patch">The merge patch. <see cref="ModelLoader.Load"/> never mutates it.</param>
public sealed record ModelLayer(string Name, JsonObject Patch)
{
    /// <summary>Names the layer in error messages.</summary>
    public string Name { get; init; } = Name ?? throw new ArgumentNullException(nameof(Name));

    /// <summary>The merge patch.</summary>
    public JsonObject Patch { get; init; } = Patch ?? throw new ArgumentNullException(nameof(Patch));
}
