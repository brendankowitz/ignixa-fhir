// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>A run of patients <c>[0, n)</c> with every injected fault recorded, in record order.</summary>
internal sealed record FaultRun(InMemoryResourceWriter Writer, IReadOnlyList<FaultRecord> Records)
{
    /// <summary>
    /// Generates patients <c>[0, <paramref name="patients"/>)</c> of <paramref name="model"/> with one engine and one ledger;
    /// with <paramref name="references"/>, each facility's reference resources come first, as in a run.
    /// </summary>
    public static FaultRun Generate(EffectiveModel model, ulong seed, int patients, bool references = false)
    {
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(seed));
        var writer = new InMemoryResourceWriter();
        var ledger = new RecordingFaultLedger();
        for (long i = 0; i < patients; i++)
        {
            if (references && engine.FacilityCount(i) == engine.FacilityOf(i))
            {
                engine.GenerateReference(engine.FacilityOf(i), writer);
            }

            engine.GeneratePatient(i, writer, ledger);
        }

        return new FaultRun(writer, ledger.Records);
    }

    public static string Id(byte[] resource) => (string)JsonNode.Parse(resource)!["id"]!;

    /// <summary>Every resource by kind and id.</summary>
    public Dictionary<(ResourceKind Kind, string Id), byte[]> ById()
    {
        Dictionary<(ResourceKind, string), byte[]> byId = [];
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            foreach (byte[] resource in Writer.Get(kind.Kind))
            {
                byId.Add((kind.Kind, Id(resource)), resource);
            }
        }

        return byId;
    }

    /// <summary>The ids of the resources a duplicate fault added, by kind.</summary>
    public HashSet<(ResourceKind Kind, string Id)> Duplicates() =>
        [.. Records.Where(record => record.Fault is FaultKind.ExactDuplicate or FaultKind.DuplicateIdentifier).Select(record => (record.Kind, record.ResourceId))];
}
