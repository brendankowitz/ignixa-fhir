// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Receives generated resources, one at a time, in generation order.
/// </summary>
public interface IResourceWriter
{
    /// <summary>
    /// Writes one resource of <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The kind of the resource.</param>
    /// <param name="resourceJson">
    /// One compact UTF-8 JSON object with no trailing newline. The span is only valid for the
    /// duration of the call; implementations that keep it must copy it.
    /// </param>
    void Write(ResourceKind kind, ReadOnlySpan<byte> resourceJson);
}
