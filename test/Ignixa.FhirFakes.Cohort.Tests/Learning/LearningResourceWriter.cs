// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// Streams engine output straight into learners, one record per resource, as if each kind were its own NDJSON file
/// named by the kind's path segment. One buffer is reused for every record, as the learner reads a record's bytes only
/// during the call.
/// </summary>
internal sealed class LearningResourceWriter(params ModelLearner[] learners) : IResourceWriter
{
    private static readonly string[] SourceNames = [.. ResourceKinds.All.Select(info => $"{info.PathSegment}.ndjson")];

    private readonly long[] _lines = new long[ResourceKinds.All.Count];
    private byte[] _buffer = new byte[1 << 14];

    public long Records { get; private set; }

    public long Written(ResourceKind kind) => _lines[(int)kind];

    public void Write(ResourceKind kind, ReadOnlySpan<byte> resourceJson)
    {
        int index = (int)kind;
        if (resourceJson.Length > _buffer.Length)
        {
            _buffer = new byte[Math.Max(resourceJson.Length, 2 * _buffer.Length)];
        }

        resourceJson.CopyTo(_buffer);
        var record = new CorpusRecord(SourceNames[index], ++_lines[index], _buffer.AsMemory(0, resourceJson.Length));
        foreach (ModelLearner learner in learners)
        {
            learner.Observe(record);
        }

        Records++;
    }
}
