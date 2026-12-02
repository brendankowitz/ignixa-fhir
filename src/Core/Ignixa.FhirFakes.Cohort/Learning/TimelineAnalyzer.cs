// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns <c>timeline</c> from the stay census, measuring what the skeleton sampler draws: <c>interAdmissionGapDays</c>
/// from each discharge to the patient's next arrival, <c>edToAdmissionHours</c> from a stay's ED arrival to its
/// admission, and <c>timeZone</c>, written as <c>us-eastern</c> only when every encounter instant carries the offset the
/// engine's rule gives it. Not thread-safe.
/// </summary>
/// <remarks>
/// Gaps come only from patients whose stays are all timed (an untimed stay hides the order); overlapping stays count as
/// a gap of 0. <c>support.timeline</c> adds <c>timeZoneMismatches</c>, the instants whose offset is not the rule's; when
/// any exist the section omits <c>timeZone</c>, which no other rule can replace. Holds no state of its own beyond its
/// support counts.
/// </remarks>
internal sealed class TimelineAnalyzer(StayCensus census) : IModelSectionAnalyzer
{
    private const int DayDecimals = 3;
    private const int HourDecimals = 2;
    private const double SecondsPerHour = 3600;

    private readonly SectionSupport _support = new();

    public string Section => "timeline";

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        if (kind is ResourceKind.HospitalEncounter or ResourceKind.EdEncounter or ResourceKind.IcuEncounter)
        {
            _support.Count(resource);
        }
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        var cells = new SectionCells(options);
        QuantileSketch gaps = cells.NewSketch();
        QuantileSketch edToAdmission = cells.NewSketch();
        int gapPatients = 0;
        int edPatients = 0;
        foreach (ReadOnlyMemory<CensusStay> stays in census.Patients)
        {
            ReadOnlySpan<CensusStay> span = stays.Span;
            bool allTimed = true;
            bool hasEd = false;
            foreach (CensusStay stay in span)
            {
                allTimed &= stay.Timed;
                if (stay.Timed && stay.EdArrival is { } edArrival)
                {
                    edToAdmission.Add(Math.Max(0, stay.Admit - edArrival) / SecondsPerHour, stay.Patient);
                    hasEd = true;
                }
            }

            edPatients += hasEd ? 1 : 0;
            if (allTimed && span.Length > 1)
            {
                for (int i = 1; i < span.Length; i++)
                {
                    gaps.Add(Math.Max(0, span[i].Arrival - span[i - 1].Discharge) / (double)CivilCalendar.SecondsPerDay, span[i].Patient);
                }

                gapPatients++;
            }
        }

        if (census.TimedValues > 0 && census.OffsetMismatches == 0)
        {
            cells.Section["timeZone"] = ModelValidator.TimeZoneRule;
        }

        var cellSupport = new CellSupport();
        if (cells.Quantiles("interAdmissionGapDays", gaps, gapPatients, DayDecimals))
        {
            cellSupport.Add(CellSupport.PathOf(Section, "interAdmissionGapDays"), gapPatients, gaps.Count);
        }

        if (cells.Quantiles("edToAdmissionHours", edToAdmission, edPatients, HourDecimals))
        {
            cellSupport.Add(CellSupport.PathOf(Section, "edToAdmissionHours"), edPatients, edToAdmission.Count);
        }

        if (cells.Section.Count > 0)
        {
            modelOut[Section] = cells.Section;
        }

        _support.Write(modelOut, Section, cells.SuppressedCells);
        cellSupport.Write(modelOut, Section);
        modelOut[SectionSupport.SupportProperty]![Section]!["timeZoneMismatches"] = census.OffsetMismatches;
    }
}
