// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// A test analyzer: counts what it observes per kind, writes those counts as its section and records its support.
/// </summary>
internal sealed class RecordingAnalyzer(string section, List<string>? completions = null, bool writeSupport = true) : IModelSectionAnalyzer
{
    private readonly SectionSupport _support = new();
    private readonly SortedDictionary<string, long> _countsByKind = new(StringComparer.Ordinal);

    public string Section => section;

    public List<ResourceKind> Observed { get; } = [];

    public Func<JsonElement, Exception?> Fault { get; init; } = _ => null;

    /// <summary>Writes extra output in <see cref="Complete"/>, to test the learner's isolation of analyzer output.</summary>
    public Action<JsonObject> AlsoWrite { get; init; } = _ => { };

    /// <summary>Thrown from <see cref="Complete"/> before anything is written, when set.</summary>
    public Exception? CompleteFault { get; init; }

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        if (Fault(resource) is { } exception)
        {
            throw exception;
        }

        Observed.Add(kind);
        _support.Count(resource);
        string name = ResourceKinds.Get(kind).Name;
        _countsByKind[name] = _countsByKind.GetValueOrDefault(name) + 1;
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        completions?.Add(section);
        if (CompleteFault is { } fault)
        {
            throw fault;
        }

        // Written in reverse ordinal order on purpose, so tests prove the learner sorts the output itself.
        var counts = new JsonObject();
        foreach ((string name, long count) in _countsByKind.Reverse())
        {
            counts[name] = count;
        }

        modelOut[section] = counts;
        if (writeSupport)
        {
            _support.Write(modelOut, section, suppressedCells: 0);
        }

        AlsoWrite(modelOut);
    }
}
