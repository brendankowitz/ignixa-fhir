using BenchmarkDotNet.Attributes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.Benchmarks;

/// <summary>
/// End-to-end throughput of the cohort engine: patients 0..99 of the shipped default model, seed 42, on one thread
/// into a <see cref="NullResourceWriter"/>, at full chart density and at the CI-scale chart density of 0.1.
/// MB/s per core = NDJSON bytes per operation (printed by <see cref="Setup"/>) divided by the mean time; resources/s
/// likewise. The cohort plan stops below 5 MB/s per core and targets 20.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(BenchmarkDotNet.Jobs.RuntimeMoniker.Net10_0)]
[RankColumn]
[MarkdownExporter]
public class CohortEngineBenchmarks
{
    private const int Patients = 100;
    private const ulong Seed = 42;

    private CohortEngine _fullDensity = null!;
    private CohortEngine _ciDensity = null!;

    [GlobalSetup]
    public void Setup()
    {
        _fullDensity = CohortEngine.Create(ModelLoader.LoadDefault(), new EngineOptions(Seed));

        ModelLayer ciLayer = ModelLoader.ReadLayer("ci-density", """{"volumes":{"chart":{"density":0.1}}}"""u8);
        EffectiveModel ciModel = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), ciLayer]);
        _ciDensity = CohortEngine.Create(ciModel, new EngineOptions(Seed));

        Report(nameof(FullDensity), _fullDensity);
        Report(nameof(CiDensity), _ciDensity);
    }

    [Benchmark(Baseline = true)]
    public long FullDensity() => Generate(_fullDensity).TotalBytes;

    [Benchmark]
    public long CiDensity() => Generate(_ciDensity).TotalBytes;

    private static NullResourceWriter Generate(CohortEngine engine)
    {
        var writer = new NullResourceWriter();
        for (long i = 0; i < Patients; i++)
        {
            engine.GeneratePatient(i, writer);
        }

        return writer;
    }

    private static void Report(string name, CohortEngine engine)
    {
        NullResourceWriter writer = Generate(engine);
        Console.WriteLine(
            $"// CohortEngine {name} per op: {writer.TotalResources} resources, {writer.TotalBytes} JSON bytes, " +
            $"{writer.TotalBytes + writer.TotalResources} NDJSON bytes");
    }
}
