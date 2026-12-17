using Ignixa.Abstractions;
using System.CommandLine;
using Ignixa.FhirFakes;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Population;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.Serialization;
using Ignixa.Specification;

namespace Ignixa.FhirFakes.Cli.Commands;

/// <summary>
/// Command for generating FHIR patient populations.
/// </summary>
internal static class PopulationCommand
{
    public static Command Create(IFhirSchemaProvider schemaProvider, string fhirVersion)
    {
        var populationCommand = new Command("population", "Generate a population of patients");

        var outOption = new Option<string>("--out") { Description = "Output folder for generated files", Required = true };
        var fromOption = new Option<string?>("--from") { Description = "City or state to generate from" };
        var countOption = new Option<int>("--count") { Description = "Number of patients to generate", DefaultValueFactory = _ => 10 };
        var resolvedReferencesOption = new Option<bool>("--resolved-references") { Description = "Create batch bundles instead of references" };
        var ndjsonOption = new Option<bool>("--ndjson") { Description = "Write ndjson files instead of bundles (implies --resolved-references)" };
        var seedOption = GenerationCliOptions.CreateSeedOption();
        var referenceTimeOption = GenerationCliOptions.CreateReferenceTimeOption();

        populationCommand.Options.Add(outOption);
        populationCommand.Options.Add(fromOption);
        populationCommand.Options.Add(countOption);
        populationCommand.Options.Add(resolvedReferencesOption);
        populationCommand.Options.Add(ndjsonOption);
        populationCommand.Options.Add(seedOption);
        populationCommand.Options.Add(referenceTimeOption);

        populationCommand.SetAction(async (parseResult, cancellationToken) =>
        {
            var outFolder = parseResult.GetValue(outOption)!;
            var from = parseResult.GetValue(fromOption);
            var count = parseResult.GetValue(countOption);
            var resolvedReferences = parseResult.GetValue(resolvedReferencesOption);
            var ndjson = parseResult.GetValue(ndjsonOption);
            var seed = parseResult.GetValue(seedOption);
            if (!GenerationCliOptions.TryParseClock(parseResult.GetValue(referenceTimeOption), out var clock, out var clockError))
            {
                Console.WriteLine($"✗ {clockError}");
                Environment.ExitCode = 2;
                return;
            }

            var options = new FakeGenerationOptions { Seed = seed, Clock = clock };
            await HandlePopulationCommand(schemaProvider, fhirVersion, outFolder, from, count, resolvedReferences, ndjson, options, cancellationToken);
        });

        return populationCommand;
    }

    private static async Task HandlePopulationCommand(
        IFhirSchemaProvider schemaProvider,
        string fhirVersion,
        string outFolder,
        string? from,
        int count,
        bool resolvedReferences,
        bool ndjson,
        FakeGenerationOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var generator = new PopulationGenerator(schemaProvider);

            // Determine the state to generate from. An unknown location is rejected before anything is written.
            string state;
            if (string.IsNullOrEmpty(from))
            {
                // Default to a state chosen by the seed, so the run stays reproducible
                state = generator.AvailableStates[(int)((uint)options.Seed % (uint)generator.AvailableStates.Count)];
                Console.WriteLine($"No location specified, using: {state}");
            }
            else
            {
                // Check if it's a city first, then fall back to state
                var city = generator.AvailableCities.FirstOrDefault(c => 
                    c.Name.Equals(from, StringComparison.OrdinalIgnoreCase));
                
                if (city != null)
                {
                    state = city.State;
                    Console.WriteLine($"Generating population from {city.Name}, {state}");
                }
                else
                {
                    var knownState = generator.AvailableStates.FirstOrDefault(s => 
                        s.Equals(from, StringComparison.OrdinalIgnoreCase));
                    if (knownState == null)
                    {
                        await WriteUnknownLocationErrorAsync(from, generator);
                        Environment.ExitCode = 2;
                        return;
                    }

                    state = knownState;
                    Console.WriteLine($"Generating population from {state}");
                }
            }

            // Ensure output directory exists
            Directory.CreateDirectory(outFolder);

            // ndjson implies resolved references
            if (ndjson)
            {
                resolvedReferences = true;
            }

            Console.WriteLine($"Generating {count} patients...");

            var contexts = new List<ScenarioContext>();
            foreach (var patient in generator.Generate(state, count, options))
            {
                contexts.Add(patient);
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (contexts.Count == 0)
            {
                Console.WriteLine("✗ No patients were generated");
                Environment.ExitCode = 1;
                return;
            }

            if (ndjson)
            {
                // Generate ndjson files - one file per resource type across all patients
                await WriteNdjsonFiles(schemaProvider, fhirVersion, outFolder, state, count, GenerationCliOptions.RunLabel(options), contexts, cancellationToken);
            }
            else if (resolvedReferences)
            {
                // Generate separate bundle files for each patient
                for (int i = 0; i < contexts.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var context = contexts[i];
                    
                    // Rewrite references for batch bundle (resolved format)
                    context.RewriteReferences(schemaProvider.ReferenceMetadataProvider, ReferenceFormat.Resolved);
                    
                    var sanitizedState = SanitizeFileName(state);
                    var filename = $"{fhirVersion}-bundle-population-{sanitizedState}-{count}-{i + 1}-{GenerationCliOptions.RunLabel(options)}.json";
                    var outputPath = Path.Combine(outFolder, filename);

                    var bundle = context.ToBatchBundle();
                    var json = bundle.SerializeToString(pretty: true);
                    await StagedFile.WriteAsync(outputPath, (writer, ct) => writer.WriteAsync(json.AsMemory(), ct), cancellationToken);

                    if ((i + 1) % 10 == 0 || i == contexts.Count - 1)
                    {
                        Console.WriteLine($"  Progress: {i + 1}/{count} patients generated");
                    }
                }

                Console.WriteLine($"✓ Generated {count} patient bundles from {state}");
            }
            else
            {
                // Generate a single large transaction bundle with all patients
                var sanitizedState = SanitizeFileName(state);
                var filename = $"{fhirVersion}-bundle-population-{sanitizedState}-{count}-{GenerationCliOptions.RunLabel(options)}.json";
                var outputPath = Path.Combine(outFolder, filename);

                // Rewrite all contexts' references to urn:uuid format for transaction bundle
                foreach (var context in contexts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    context.RewriteReferences(schemaProvider.ReferenceMetadataProvider, ReferenceFormat.UrnUuid);
                }

                // Combine all contexts' resources into a single transaction bundle
                var allResources = contexts.SelectMany(c => c.AllResources).ToList();
                var combinedBundle = ResourceBundleComposer.ToTransactionBundle(allResources);

                var json = combinedBundle.SerializeToString(pretty: true);
                await StagedFile.WriteAsync(outputPath, (writer, ct) => writer.WriteAsync(json.AsMemory(), ct), cancellationToken);

                Console.WriteLine($"✓ Generated population bundle: {outputPath}");
                Console.WriteLine($"  Total resources: {allResources.Count}");
            }
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("✗ Operation cancelled.");
            Environment.ExitCode = 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"✗ Error: {ex.Message}");
            Console.WriteLine(ex.StackTrace);
            Environment.ExitCode = 1;
        }
    }

    private static async Task WriteUnknownLocationErrorAsync(string from, PopulationGenerator generator)
    {
        await Console.Error.WriteLineAsync($"✗ Unknown --from location '{from}'. Use a state or a known city in one (e.g. Boston).");
        await Console.Error.WriteLineAsync("Available states:");
        foreach (var state in generator.AvailableStates)
        {
            await Console.Error.WriteLineAsync($"  - {state}");
        }
    }

    private static async Task WriteNdjsonFiles(
        IFhirSchemaProvider schemaProvider,
        string fhirVersion,
        string outFolder,
        string state,
        int count,
        string runLabel,
        List<ScenarioContext> contexts,
        CancellationToken cancellationToken)
    {
        // Rewrite references for all contexts to resolved format
        foreach (var context in contexts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            context.RewriteReferences(schemaProvider.ReferenceMetadataProvider, ReferenceFormat.Resolved);
        }

        // Group all resources by type across all patients
        var allResourcesByType = contexts
            .SelectMany(c => c.AllResources)
            .GroupBy(r => r.ResourceType)
            .ToDictionary(g => g.Key, g => g.ToList());

        int totalResources = 0;

        // Write one ndjson file per resource type
        foreach (var (resourceType, resources) in allResourcesByType)
        {
            var sanitizedState = SanitizeFileName(state);
            var filename = $"{fhirVersion}-population-{sanitizedState}-{resourceType}-{count}-{runLabel}.ndjson";
            var outputPath = Path.Combine(outFolder, filename);

            // NDJSON separates records with a line feed on every platform, never the platform newline
            await StagedFile.WriteAsync(
                outputPath,
                async (writer, ct) =>
                {
                    foreach (var resource in resources)
                    {
                        await writer.WriteAsync(resource.SerializeToString().AsMemory(), ct);
                        await writer.WriteAsync("\n".AsMemory(), ct);
                    }
                },
                cancellationToken);
            totalResources += resources.Count;

            // Reported once the file is published, so a failed write never follows a success message.
            Console.WriteLine($"  Written {resources.Count} {resourceType} resources to {Path.GetFileName(outputPath)}");
        }

        Console.WriteLine($"✓ Generated {count} patients in ndjson format from {state}");
        Console.WriteLine($"  Total resources: {totalResources}");
    }

    private static string SanitizeFileName(string fileName)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        return string.Join("", fileName.Split(invalidChars, StringSplitOptions.RemoveEmptyEntries));
    }
}
