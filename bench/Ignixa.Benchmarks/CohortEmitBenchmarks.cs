using System.Buffers;
using BenchmarkDotNet.Attributes;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.Benchmarks;

/// <summary>
/// Throughput of the cohort chart observation emitter: 10,000 observations per operation into a
/// reused <see cref="ArrayBufferWriter{T}"/>, each issued after its effective time and every fifth carrying its reference
/// range, as the default model's ICU chart rounds do; <see cref="ChartObservationsWithoutIssuedOrRange"/> writes the same
/// rows without either, the row set of the engine version 4 benchmark. MB/s per core = bytes per operation (printed by
/// <see cref="Setup"/>) divided by the mean time. The cohort plan stops below 5 MB/s per core.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(BenchmarkDotNet.Jobs.RuntimeMoniker.Net10_0)]
[RankColumn]
[MarkdownExporter]
public class CohortEmitBenchmarks
{
    private const int Observations = 10_000;

    private static readonly (string Code, string Display, string Unit, double Low, byte Scale)[] Items =
    [
        ("chart-1001", "Heart rate", "beats/min", 55, 0),
        ("chart-1002", "Respiratory rate", "breaths/min", 10, 0),
        ("chart-1003", "Temperature", "°C", 36.1, 1),
        ("chart-1004", "Oxygen saturation", "%", 90, 0),
        ("chart-1005", "Non-invasive systolic blood pressure", "mmHg", 95, 0),
        ("chart-1006", "Central venous pressure", "mmHg", 2.5, 1),
    ];

    private readonly ArrayBufferWriter<byte> _output = new(Observations * 1024);
    private readonly ChartObservationEmitter _emitter = new(new ChartShape(
        "http://ignixa.dev/fhir/cohort/StructureDefinition/chart-observation",
        "http://ignixa.dev/fhir/cohort/identifier/chart-observation",
        "http://ignixa.dev/fhir/cohort/CodeSystem/chart-item",
        "vital-signs"));

    private ChartObservationValues[] _rows = null!;
    private ChartObservationValues[] _plainRows = null!;

    [GlobalSetup]
    public void Setup()
    {
        _rows = new ChartObservationValues[Observations];
        for (int i = 0; i < Observations; i++)
        {
            var item = Items[i % Items.Length];
            bool ranged = i % 5 == 0;
            _rows[i] = new ChartObservationValues(
                $"0193a000-0000-8000-8000-{i:x12}",
                $"chart-{i}",
                item.Code,
                item.Display,
                $"0193a000-0000-8000-8000-{i / 2000:x12}",
                $"0193a000-0000-8000-9000-{i / 500:x12}",
                1_700_000_000L + (i * 900L),
                ScaledDecimal.Round(item.Low + (i % 37 * 0.7), item.Scale),
                item.Unit)
            {
                IssuedEpoch = 1_700_000_000L + (i * 900L) + 600,
                ReferenceLow = ranged ? ScaledDecimal.Round(item.Low, item.Scale) : null,
                ReferenceHigh = ranged ? ScaledDecimal.Round(item.Low * 2, item.Scale) : null,
            };
        }

        _plainRows = [.. _rows.Select(row => row with { IssuedEpoch = null, ReferenceLow = null, ReferenceHigh = null })];
        Console.WriteLine($"// CohortEmit bytes per op: {ChartObservations()}; without issued or range: {ChartObservationsWithoutIssuedOrRange()}");
    }

    [Benchmark]
    public int ChartObservations()
    {
        _output.ResetWrittenCount();
        foreach (ref readonly ChartObservationValues row in _rows.AsSpan())
        {
            _emitter.Write(in row, _output);
        }

        return _output.WrittenCount;
    }

    [Benchmark]
    public int ChartObservationsWithoutIssuedOrRange()
    {
        _output.ResetWrittenCount();
        foreach (ref readonly ChartObservationValues row in _plainRows.AsSpan())
        {
            _emitter.Write(in row, _output);
        }

        return _output.WrittenCount;
    }
}
