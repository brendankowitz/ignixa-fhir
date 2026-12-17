using System.Buffers;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;
using Ignixa.FhirFakes.Scenarios.Predefined;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.Benchmarks;

/// <summary>
/// Throughput of Ignixa Fakes' object-graph builders, serialized to compact NDJSON into a reused
/// <see cref="ArrayBufferWriter{T}"/>, for comparison with the cohort's byte emitters (<see cref="CohortEmitBenchmarks"/>,
/// <see cref="CohortEngineBenchmarks"/>). <see cref="ChartObservations"/> builds vital-sign observations shaped like the
/// cohort's chart rows, <see cref="Patients"/> seeded patients with names, and <see cref="DiabeticScenarios"/> whole
/// predefined scenarios. MB/s per core = NDJSON bytes per operation (printed by <see cref="Setup"/>) divided by the mean time.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(BenchmarkDotNet.Jobs.RuntimeMoniker.Net10_0)]
[RankColumn]
[MarkdownExporter]
public class FakesBuilderBenchmarks
{
    private const int Observations = 1_000;
    private const int PatientCount = 100;
    private const int ScenarioCount = 10;

    private static readonly (FhirCode Code, string Unit, double Low)[] Items =
    [
        (VitalSigns.HeartRate, "/min", 55),
        (VitalSigns.RespiratoryRate, "/min", 10),
        (VitalSigns.BodyTemperature, "Cel", 36.1),
        (VitalSigns.OxygenSaturation, "%", 90),
        (VitalSigns.BloodPressureSystolic, "mm[Hg]", 95),
    ];

    private readonly IFhirSchemaProvider _schema = new R4CoreSchemaProvider();
    private readonly ArrayBufferWriter<byte> _output = new(1 << 20);

    [GlobalSetup]
    public void Setup()
    {
        Report(nameof(ChartObservations), Observations, ChartObservations);
        Report(nameof(Patients), PatientCount, Patients);
        Report(nameof(DiabeticScenarios), ScenarioCount, DiabeticScenarios);
    }

    [Benchmark(Baseline = true)]
    public long ChartObservations()
    {
        _output.ResetWrittenCount();
        for (int i = 0; i < Observations; i++)
        {
            var item = Items[i % Items.Length];
            ResourceJsonNode observation = ObservationBuilder.Create(_schema)
                .WithId($"chart-{i}")
                .WithStatus("final")
                .WithCategory("vital-signs", "http://terminology.hl7.org/CodeSystem/observation-category", "Vital Signs")
                .WithCode(item.Code.Code, item.Code.System, item.Code.Display)
                .WithSubject("patient-1")
                .WithEffectiveDateTime(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i * 15).ToString("o", CultureInfo.InvariantCulture))
                .WithQuantityValue((decimal)(item.Low + (i % 37 * 0.7)), item.Unit, "http://unitsofmeasure.org")
                .Build();
            Write(observation);
        }

        return _output.WrittenCount;
    }

    [Benchmark]
    public long Patients()
    {
        _output.ResetWrittenCount();
        for (int i = 0; i < PatientCount; i++)
        {
            Write(PatientBuilderFactory.Create(_schema, i).WithName().Build());
        }

        return _output.WrittenCount;
    }

    [Benchmark]
    public long DiabeticScenarios()
    {
        _output.ResetWrittenCount();
        for (int i = 0; i < ScenarioCount; i++)
        {
            ScenarioContext context = _schema.GetDiabeticPatient();
            foreach (ResourceJsonNode resource in context.AllResources)
            {
                Write(resource);
            }
        }

        return _output.WrittenCount;
    }

    private void Write(ResourceJsonNode resource)
    {
        _output.Write(resource.SerializeToBytes().Span);
        _output.Write("\n"u8);
    }

    private void Report(string name, int resourcesOrScenarios, Func<long> run)
    {
        long bytes = run();
        Console.WriteLine($"// FakesBuilder {name} per op: {resourcesOrScenarios} units, {bytes} NDJSON bytes");
    }
}
