// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns one section of the cohort model from a streamed corpus. Implementations accumulate bounded state only
/// (counters, sketches, per-patient sets at most): the learner never buffers records.
/// </summary>
internal interface IModelSectionAnalyzer
{
    /// <summary>The top-level model property this analyzer writes, e.g. <c>population</c>; unique per learner.</summary>
    string Section { get; }

    /// <summary>
    /// Observes one resource whose kind resolved. Every analyzer sees every resolved record, in corpus order, and ignores
    /// the kinds it does not learn from.
    /// </summary>
    /// <param name="kind">The resolved kind.</param>
    /// <param name="resource">The resource; valid only for the duration of the call, so copy out anything kept.</param>
    /// <exception cref="InvalidDataException">The resource is malformed for this section. The message should not name
    /// the record: the learner prefixes <c>&lt;source&gt;:&lt;line&gt;: </c>. It must never quote row-level values.</exception>
    void Observe(ResourceKind kind, JsonElement resource);

    /// <summary>
    /// Writes the section to <paramref name="modelOut"/>[<see cref="Section"/>] and its support record to
    /// <c>modelOut.support[Section]</c> as <c>{patients, records, suppressedCells}</c>, suppressing every cell resting on
    /// fewer than <see cref="LearnOptions.MinPatientsPerCell"/> patients. Called once.
    /// </summary>
    /// <param name="modelOut">A fresh, empty object for this analyzer alone. The learner copies out the section and its
    /// support record and throws <see cref="InvalidOperationException"/> if anything else was written or the support
    /// record is missing.</param>
    /// <param name="options">The learner's hygiene policy.</param>
    void Complete(JsonObject modelOut, LearnOptions options);
}
