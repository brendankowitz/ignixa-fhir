// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics;
using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Measures what a model produces by generating a run's first patients, and facility 0's reference resources, into
/// counting writers. Everything measured except <see cref="CalibrationResult.Elapsed"/> is a pure function of the
/// engine's model and seed and the patient count. This is the library's only use of a clock, and the time it reads
/// affects no estimate.
/// </summary>
public static class CalibrationRun
{
    private const int TopPercentDivisor = 100;

    /// <summary>
    /// Generates patients <c>[0, <paramref name="patients"/>)</c> with <paramref name="engine"/> on the calling thread
    /// and returns their uncompressed NDJSON totals by kind (every kind, including empty ones), the share of their bytes
    /// held by the largest 1% of them, and the time generation took. Facility 0's reference totals are returned
    /// separately, with <c>topology.patientsPerFacility</c>, because a run emits them once per facility rather than per
    /// patient; every facility's reference output has the same resources and, apart from the digits of its index, the
    /// same bytes.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="patients"/> is less than 1.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; observed before each patient.</exception>
    public static CalibrationResult Measure(CohortEngine engine, int patients, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentOutOfRangeException.ThrowIfLessThan(patients, 1);

        var writer = new NullResourceWriter();
        long[] patientBytes = new long[patients];
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < patients; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long before = NdjsonBytes(writer);
            engine.GeneratePatient(i, writer);
            patientBytes[i] = NdjsonBytes(writer) - before;
        }

        var facility = new NullResourceWriter();
        engine.GenerateReference(0, facility);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);

        return new CalibrationResult(
            patients,
            NdjsonTotals(writer),
            TopPercentShare(patientBytes),
            elapsed,
            NdjsonTotals(facility),
            engine.Model.Model.Topology.PatientsPerFacility);
    }

    /// <summary>NDJSON adds one newline per resource to the JSON bytes the writer counts.</summary>
    private static long NdjsonBytes(NullResourceWriter writer) => writer.TotalBytes + writer.TotalResources;

    private static SortedDictionary<string, KindTotals> NdjsonTotals(NullResourceWriter writer)
    {
        var byKind = new SortedDictionary<string, KindTotals>(StringComparer.Ordinal);
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            long resources = writer.Resources(info.Kind);
            byKind.Add(info.Name, new KindTotals(resources, writer.Bytes(info.Kind) + resources));
        }

        return byKind;
    }

    private static double TopPercentShare(long[] patientBytes)
    {
        long total = patientBytes.Sum();
        if (total == 0)
        {
            return 0;
        }

        int top = (patientBytes.Length + TopPercentDivisor - 1) / TopPercentDivisor;
        long topBytes = patientBytes.OrderDescending().Take(top).Sum();
        return (double)topBytes / total;
    }
}
