// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Corpus;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Learning;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;
using Xunit.Abstractions;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Calibration;

/// <summary>
/// A structural report against a corpus the user keeps locally, gated like <see cref="LocalCorpusTests"/> on
/// <see cref="LocalCorpusTests.CorpusVariable"/> and <see cref="LocalCorpusTests.KindsVariable"/>, so it never runs in CI
/// and no corpus byte enters the repository. A 100-patient run of the default model and the corpus are reduced to the
/// same skeleton: the kinds present and, per kind, every element path with its JSON type and every reference path with
/// its target type. The default model's shapes are standards-led, so differences are expected and only their counts
/// are written to the test output; no value, element or path is compared, printed or asserted. The test fails only when
/// a record resolves to no kind, which would make the counts meaningless.
/// </summary>
public sealed class LocalSkeletonReportTests(ITestOutputHelper output) : IDisposable
{
    private const string Patients = "100";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [SkippableFact]
    public async Task GivenALocalCorpus_WhenADefaultModelRunIsReducedToItsSkeleton_ThenEveryRecordResolvesAndTheStructuralDifferenceCountIsReported()
    {
        // Arrange
        string? corpus = Environment.GetEnvironmentVariable(LocalCorpusTests.CorpusVariable);
        string? kinds = Environment.GetEnvironmentVariable(LocalCorpusTests.KindsVariable);
        Skip.If(
            string.IsNullOrEmpty(corpus) || string.IsNullOrEmpty(kinds),
            $"Set {LocalCorpusTests.CorpusVariable} (a local corpus directory, .zip or .ndjson[.gz] file) and {LocalCorpusTests.KindsVariable} (its kind map JSON) to compare a run's skeleton with a local corpus's.");
        KindMap corpusKinds = await KindMapFiles.ReadAsync(new FileInfo(kinds!), CancellationToken.None);
        string run = _temp.Sub("run");
        int generated = await RunCommand.Create(_ => null).Parse(["--patients", Patients, "--out", run])
            .InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = TextWriter.Null });
        generated.ShouldBe(ExitCodes.Ok);

        // Act
        Skeleton expected = await Skeleton.ReadAsync(corpus!, corpusKinds);
        Skeleton actual = await Skeleton.ReadAsync(run, KindMap.ForEngine(ModelLoader.LoadDefault()));
        List<Difference> differences = [.. Skeleton.Differences(expected, actual)];
        List<Difference> undocumented = [.. differences.Where(difference => !IsDocumented(difference))];

        // Assert
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"corpus: {expected.Unresolved} unresolved, {expected.Kinds.Count} kinds; run: {actual.Unresolved} unresolved, {actual.Kinds.Count} kinds; {differences.Count} structural differences, {differences.Count - undocumented.Count} documented, {undocumented.Count} other."));
        expected.Unresolved.ShouldBe(0, "every corpus record should resolve to a kind through the kind map");
        actual.Unresolved.ShouldBe(0, "every run record should resolve to a kind through the engine's kind map");
    }

    // The documented design choices a run may differ by; each is a feature the run has and the corpus lacks. Canonicals
    // need no entry: they are values, and no value enters a skeleton.
    private static bool IsDocumented(Difference difference) =>
        difference.OnlyIn == Side.Run && difference.Feature switch
        {
            // Every kind carries a source-style business identifier (docs page, "Output format").
            "shape identifier[].system:string" or "shape identifier[].value:string" => true,

            // Catalogued faults (docs "Fault catalogue"), applied at authored rates to the kinds the catalogue lists: a
            // coded element carried as free text only, and a generic narrative.
            "shape code.text:string" => FaultCatalogue.Get(FaultKind.FreeTextCode).AppliesTo.Contains(difference.Kind),
            "shape text.div:string" or "shape text.status:string" => FaultCatalogue.Get(FaultKind.BoilerplateNarrative).AppliesTo.Contains(difference.Kind),

            // A hospital dispense's hand-over time: the catalogue rates ReducedDatePrecision on hospital dispenses (docs
            // "Fault catalogue"), and it is their only event time, so the fault needs it.
            "shape whenHandedOver:string" => FaultCatalogue.Get(FaultKind.ReducedDatePrecision).AppliesTo.Contains(difference.Kind),
            _ => false,
        };

    private enum Side
    {
        Corpus,
        Run,
    }

    /// <summary>A kind (<see cref="Feature"/> null) or a feature of a shared kind present on one side only.</summary>
    private sealed record Difference(ResourceKind Kind, Side OnlyIn, string? Feature);

    /// <summary>
    /// The structure of a set of NDJSON records, per kind: <c>shape &lt;path&gt;:&lt;json type&gt;</c> for every leaf, with
    /// array steps written <c>[]</c>, and <c>reference &lt;path&gt; -&gt; &lt;target type&gt;</c> for every Reference.
    /// Only element names and resource type names enter it.
    /// </summary>
    private sealed class Skeleton
    {
        private readonly SortedDictionary<ResourceKind, SortedSet<string>> _features = [];

        public long Unresolved { get; private set; }

        public IReadOnlyCollection<ResourceKind> Kinds => _features.Keys;

        public static async Task<Skeleton> ReadAsync(string input, KindMap kinds)
        {
            var skeleton = new Skeleton();
            var reader = new CorpusReader();
            await foreach (CorpusRecord record in reader.ReadAsync(input, CancellationToken.None))
            {
                skeleton.Observe(record, kinds);
            }

            return skeleton;
        }

        // Each kind present in only one skeleton, then each feature of a shared kind present in only one.
        public static IEnumerable<Difference> Differences(Skeleton corpus, Skeleton run)
        {
            foreach (ResourceKind kind in corpus._features.Keys.Union(run._features.Keys).Order())
            {
                bool inCorpus = corpus._features.TryGetValue(kind, out SortedSet<string>? expected);
                bool inRun = run._features.TryGetValue(kind, out SortedSet<string>? actual);
                if (!inCorpus || !inRun)
                {
                    yield return new Difference(kind, inCorpus ? Side.Corpus : Side.Run, null);
                    continue;
                }

                foreach (string feature in expected!.Except(actual!, StringComparer.Ordinal))
                {
                    yield return new Difference(kind, Side.Corpus, feature);
                }

                foreach (string feature in actual!.Except(expected!, StringComparer.Ordinal))
                {
                    yield return new Difference(kind, Side.Run, feature);
                }
            }
        }

        private static string JsonType(JsonValueKind kind) => kind switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Null => "null",
            JsonValueKind.Object => "object",
            _ => "array",
        };

        // The resource type a literal reference names ([base/]Type/id[/_history/v]), or "non-literal".
        private static string TargetType(string reference)
        {
            int history = reference.IndexOf("/_history/", StringComparison.Ordinal);
            ReadOnlySpan<char> path = history < 0 ? reference : reference.AsSpan(0, history);
            int slash = path.LastIndexOf('/');
            if (slash <= 0)
            {
                return "non-literal";
            }

            ReadOnlySpan<char> type = path[..slash];
            type = type[(type.LastIndexOf('/') + 1)..];
            return FhirReference.IsResourceTypeName(type) ? type.ToString() : "non-literal";
        }

        // As the learner resolves: any mapped profile first, then the file stem.
        private static bool TryResolve(CorpusRecord record, string resourceType, JsonElement root, KindMap kinds, out ResourceKind kind)
        {
            if (root.TryGetProperty("meta", out JsonElement meta) && meta.TryGetProperty("profile", out JsonElement profiles))
            {
                foreach (JsonElement profile in profiles.EnumerateArray())
                {
                    if (kinds.TryResolve(resourceType, profile.GetString(), sourceFileStem: null, out kind))
                    {
                        return true;
                    }
                }
            }

            return kinds.TryResolve(resourceType, profile: null, KindMap.FileStemOf(record.SourceName), out kind);
        }

        private static void Walk(JsonElement element, string path, SortedSet<string> features)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    if (element.TryGetProperty("reference", out JsonElement reference) && reference.ValueKind == JsonValueKind.String)
                    {
                        features.Add($"reference {path} -> {TargetType(reference.GetString()!)}");
                    }

                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        Walk(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}", features);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        Walk(item, $"{path}[]", features);
                    }

                    break;
                default:
                    features.Add($"shape {path}:{JsonType(element.ValueKind)}");
                    break;
            }
        }

        private void Observe(CorpusRecord record, KindMap kinds)
        {
            using JsonDocument document = JsonDocument.Parse(record.Json);
            JsonElement root = document.RootElement;
            string resourceType = root.GetProperty("resourceType").GetString()!;
            if (!TryResolve(record, resourceType, root, kinds, out ResourceKind kind))
            {
                Unresolved++;
                return;
            }

            if (!_features.TryGetValue(kind, out SortedSet<string>? features))
            {
                features = new SortedSet<string>(StringComparer.Ordinal);
                _features.Add(kind, features);
            }

            Walk(root, string.Empty, features);
        }
    }
}
