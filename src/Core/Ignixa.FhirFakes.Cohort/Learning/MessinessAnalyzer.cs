// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns the <c>messiness</c> section from the learner's <see cref="FaultCensus"/>: <c>scale</c> 1 and
/// <c>faults.&lt;fault&gt;.&lt;kind&gt;</c>, each catalogued fault's rate on each kind it applies to, the share of the
/// kind's examined records that could show the fault and do (see <see cref="FaultCensus"/>), rounded to
/// <see cref="RateDecimals"/>. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>A rate is a share resting on the patients of its trials, suppressed as <see cref="SectionCells.ShareValue"/>
/// suppresses any share: when they are too few, or when the patients with the fault, or those without, are some but too
/// few. A kind with no trials is not written. Merged over a model, an unwritten rate keeps the model's.</para>
/// <para>Support (<c>support.messiness</c>): the examined records and their patients, <c>copies</c> (the exact copies the
/// learner withheld from every other section), the exact trials of every written rate in <c>cells</c>, and
/// <c>unclassified</c>: the records of each oddity no catalogued fault explains, by <c>&lt;kind&gt;.&lt;element
/// path&gt;</c>. Verification warns about every unclassified path; none is ever learned as a fault.</para>
/// </remarks>
internal sealed class MessinessAnalyzer(FaultCensus faults) : IModelSectionAnalyzer
{
    /// <summary>The decimals a learned rate keeps: two significant figures of a rate of one in ten thousand.</summary>
    public const int RateDecimals = 6;

    public string Section => "messiness";

    /// <summary>Does nothing: the learner feeds the census every record before the analyzers.</summary>
    public void Observe(ResourceKind kind, JsonElement resource)
    {
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        var cells = new SectionCells(options);
        var cellSupport = new CellSupport();
        var rates = new JsonObject();
        foreach ((FaultKind fault, ResourceKind kind, long trials, long hits, int patients, int withHit, int withMiss) in faults.Cells())
        {
            if (cells.ShareValue(hits, trials, patients, withHit, withMiss, RateDecimals) is not { } rate)
            {
                continue;
            }

            string faultName = fault.ToString();
            string kindName = ResourceKinds.Get(kind).Name;
            if (rates[faultName] is not JsonObject byKind)
            {
                byKind = [];
                rates[faultName] = byKind;
            }

            byKind[kindName] = rate;
            cellSupport.Add(CellSupport.PathOf(Section, "faults", faultName, kindName), patients, trials);
        }

        modelOut[Section] = new JsonObject { ["scale"] = 1, ["faults"] = rates };

        var unclassified = new JsonObject();
        foreach ((string path, long count) in faults.Unclassified())
        {
            unclassified[path] = count;
        }

        modelOut[SectionSupport.SupportProperty] = new JsonObject
        {
            [Section] = new JsonObject
            {
                [SectionSupport.PatientsProperty] = faults.Patients,
                [SectionSupport.RecordsProperty] = faults.Records,
                [SectionSupport.SuppressedCellsProperty] = cells.SuppressedCells,
                ["copies"] = faults.Copies,
                ["unclassified"] = unclassified,
            },
        };
        cellSupport.Write(modelOut, Section);
    }
}
