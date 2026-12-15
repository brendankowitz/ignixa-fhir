using Ignixa.Abstractions;
using System.CommandLine;
using Ignixa.FhirFakes;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.EdgeCases;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Population;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification;

namespace Ignixa.FhirFakes.Cli.Commands;

/// <summary>
/// Command for generating single FHIR resources.
/// </summary>
internal static class ResourceCommand
{
    public static Command Create(IFhirSchemaProvider schemaProvider, string fhirVersion)
    {
        var resourceCommand = new Command("resource", "Generate a single FHIR resource");

        var resourceTypeArg = new Argument<string>("resourceType") { Description = "The FHIR resource type (e.g., Patient, Observation)" };
        var stateNameArg = new Argument<string?>("stateName") { Description = "Optional state/builder name (e.g., BloodGlucose for Observation)", Arity = ArgumentArity.ZeroOrOne, DefaultValueFactory = _ => null };

        var outOption = new Option<string>("--out") { Description = "Output folder for generated files", Required = true };
        var firstnameOption = new Option<string?>("--firstname") { Description = "Patient first name" };
        var surnameOption = new Option<string?>("--surname") { Description = "Patient surname" };
        var fromOption = new Option<string?>("--from") { Description = "City to generate from" };
        var validateOption = new Option<bool>("--validate") { Description = "Validate generated resource against schema", DefaultValueFactory = _ => false };
        var edgeCasesOption = new Option<string?>("--edge-cases") { Description = "Enable edge-case perturbation. Optionally specify comma-separated selectors (families or categories).", Arity = ArgumentArity.ZeroOrOne };
        var seedOption = new Option<int?>("--seed") { Description = "Seed for reproducible generation, including edge cases. When omitted, each run produces a new resource" };
        var referenceTimeOption = GenerationCliOptions.CreateReferenceTimeOption();
        var includeInvalidOption = new Option<bool>("--include-invalid") { Description = "Include non-validity-preserving (MayViolate/AlwaysInvalid) strategies when edge-cases are enabled", DefaultValueFactory = _ => false };
        var densityOption = new Option<string?>("--density") { Description = "Generation density: minimal|realistic|maximum (default minimal). realistic/maximum use the schema generator for ANY resource type and therefore IGNORE --firstname/--surname/--from and the Observation stateName specialization. realistic currently behaves identically to minimal." };
        var themeOption = new Option<string?>("--theme") { Description = "Clinical theme for coherent code selection with --density maximum (e.g. cardiology, endocrinology, orthopedic-surgery). Omit for a random theme per resource; use 'none' to disable theming." };
        var verboseOption = new Option<bool>("--verbose") { Description = "Print full exception details (type and stack trace) on error", DefaultValueFactory = _ => false };

        resourceCommand.Arguments.Add(resourceTypeArg);
        resourceCommand.Arguments.Add(stateNameArg);
        resourceCommand.Options.Add(outOption);
        resourceCommand.Options.Add(firstnameOption);
        resourceCommand.Options.Add(surnameOption);
        resourceCommand.Options.Add(fromOption);
        resourceCommand.Options.Add(validateOption);
        resourceCommand.Options.Add(edgeCasesOption);
        resourceCommand.Options.Add(seedOption);
        resourceCommand.Options.Add(includeInvalidOption);
        resourceCommand.Options.Add(densityOption);
        resourceCommand.Options.Add(themeOption);
        resourceCommand.Options.Add(verboseOption);
        resourceCommand.Options.Add(referenceTimeOption);

        resourceCommand.SetAction(async (parseResult, cancellationToken) =>
        {
            var resourceType = parseResult.GetValue(resourceTypeArg)!;
            var stateName = parseResult.GetValue(stateNameArg);
            var outFolder = parseResult.GetValue(outOption)!;
            var firstname = parseResult.GetValue(firstnameOption);
            var surname = parseResult.GetValue(surnameOption);
            var from = parseResult.GetValue(fromOption);
            var validate = parseResult.GetValue(validateOption);

            var edgeCasesEnabled = parseResult.GetResult(edgeCasesOption) is not null;
            var edgeCasesValue = parseResult.GetValue(edgeCasesOption);
            var selectors = ParseSelectors(edgeCasesValue);
            var explicitSeed = parseResult.GetValue(seedOption);
            var includeInvalid = parseResult.GetValue(includeInvalidOption);
            var verbose = parseResult.GetValue(verboseOption);
            var seed = explicitSeed ?? GenerateSeed();

            if (!GenerationCliOptions.TryParseClock(parseResult.GetValue(referenceTimeOption), out var clock, out var clockError))
            {
                await Console.Error.WriteLineAsync($"✗ {clockError}");
                Environment.ExitCode = 2;
                return;
            }

            if (!TryParseDensity(parseResult.GetValue(densityOption), out var density))
            {
                await Console.Error.WriteLineAsync($"✗ Invalid --density value '{parseResult.GetValue(densityOption)}'. Use minimal, realistic, or maximum.");
                Environment.ExitCode = 2;
                return;
            }

            if (!TryParseTheme(parseResult.GetValue(themeOption), out var theme))
            {
                await Console.Error.WriteLineAsync($"✗ Invalid --theme value '{parseResult.GetValue(themeOption)}'. Use a clinical domain name (e.g. cardiology, orthopedic-surgery) or 'none'.");
                Environment.ExitCode = 2;
                return;
            }

            // The schema generator takes any resource type, so the name is checked here, with FHIR's case sensitivity:
            // the provider's own lookup ignores case and would write a resource whose resourceType is misspelt.
            if (density != GenerationDensity.Minimal)
            {
                string? schemaName = schemaProvider.ResourceTypeNames.FirstOrDefault(name => name.Equals(resourceType, StringComparison.OrdinalIgnoreCase));
                if (!string.Equals(schemaName, resourceType, StringComparison.Ordinal))
                {
                    string hint = schemaName is null ? string.Empty : $" Did you mean '{schemaName}'?";
                    await Console.Error.WriteLineAsync($"✗ '{resourceType}' is not a FHIR {fhirVersion.ToUpperInvariant()} resource type; names are case-sensitive.{hint}");
                    Environment.ExitCode = 2;
                    return;
                }
            }

            // Resolved before anything is generated, so a mistyped selector cannot replace a seeded run's output.
            IReadOnlyList<IEdgeCaseStrategy>? edgeCaseStrategies = null;
            if (edgeCasesEnabled)
            {
                edgeCaseStrategies = EdgeCaseCatalog.CreateDefault().Resolve(selectors, out var unmatched);
                if (unmatched.Count > 0)
                {
                    foreach (var selector in unmatched)
                        await Console.Error.WriteLineAsync($"✗ Unknown --edge-cases selector: '{selector}'");
                    Environment.ExitCode = 2;
                    return;
                }
            }

            if (edgeCasesEnabled && explicitSeed is null)
                Console.WriteLine($"Seed: {seed}  (pass --seed {seed} to replay)");

            await HandleResourceCommand(schemaProvider, fhirVersion, resourceType, stateName, outFolder,
                firstname, surname, from, validate, edgeCaseStrategies, seed, replaceExisting: explicitSeed is not null, includeInvalid, density, theme, clock, verbose, cancellationToken);
        });

        return resourceCommand;
    }

    /// <summary>
    /// The CLI's only unseeded entropy: a fresh seed for runs without <c>--seed</c>, printed for edge-case runs so
    /// they can be replayed.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Random is used for test data generation only")]
    private static int GenerateSeed() => Random.Shared.Next();

    private static bool TryParseDensity(string? value, out GenerationDensity density)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            density = GenerationDensity.Minimal;
            return true;
        }

        var trimmed = value.Trim();
        if (char.IsDigit(trimmed[0]))
        {
            density = GenerationDensity.Minimal;
            return false;
        }

        return Enum.TryParse(trimmed, ignoreCase: true, out density)
            && Enum.IsDefined(density);
    }

    internal static bool TryParseTheme(string? value, out ClinicalDomain? theme)
    {
        theme = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var trimmed = value.Trim().Replace("-", string.Empty, StringComparison.Ordinal);
        if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            theme = ClinicalDomain.Unspecified;
            return true;
        }

        if (trimmed.Length > 0 && char.IsDigit(trimmed[0]))
            return false;

        if (Enum.TryParse<ClinicalDomain>(trimmed, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed)
            && parsed != ClinicalDomain.Unspecified)
        {
            theme = parsed;
            return true;
        }

        return false;
    }

    private static string[] ParseSelectors(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Lowercase used for filename normalization, matching existing CLI conventions")]
    private static async Task HandleResourceCommand(
        IFhirSchemaProvider schemaProvider,
        string fhirVersion,
        string resourceType,
        string? stateName,
        string outFolder,
        string? firstname,
        string? surname,
        string? from,
        bool validate,
        IReadOnlyList<IEdgeCaseStrategy>? edgeCaseStrategies,
        int seed,
        bool replaceExisting,
        bool includeInvalid,
        GenerationDensity density,
        ClinicalDomain? theme,
        TimeProvider clock,
        bool verbose,
        CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(outFolder);

            if (density != GenerationDensity.Minimal)
            {
                var faker = new SchemaBasedFhirResourceFaker(schemaProvider, seed, clock) { Density = density, Theme = theme };
                var resource = faker.Generate(resourceType);
                await WriteResourceAsync(
                    resource,
                    resourceType,
                    $"{resourceType} ({density})",
                    $"{resourceType.ToLowerInvariant()}-{density.ToString().ToLowerInvariant()}");
            }
            else if (resourceType.Equals("Patient", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResourceAsync(StandalonePatient(schemaProvider).Build(), "Patient", "Patient", "patient");
            }
            else if (resourceType.Equals("Observation", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(stateName))
            {
                if (!ObservationStateCatalog.TryCreate(stateName, out var observationState))
                {
                    await Console.Error.WriteLineAsync($"✗ Unknown observation state: {stateName}");
                    await Console.Error.WriteLineAsync("Available states:");
                    foreach (var name in ObservationStateCatalog.GetNames())
                        await Console.Error.WriteLineAsync($"  - {name}");
                    Environment.ExitCode = 2;
                    return;
                }

                // Match the standalone Patient id for the same seed and patient options. Scenario scopes give each
                // Observation state its own id; resolved references keep Patient/{id}.
                string patientId = StandalonePatient(schemaProvider).Build().Id;
                var context = new ScenarioBuilder(schemaProvider, new FakeGenerationOptions { Seed = seed, Clock = clock })
                    .WithResolvedReferences()
                    .WithTheme(theme)
                    .AddState(new PatientBuilderState(static builder => builder, sp => StandalonePatient(sp).WithId(patientId)))
                    .AddState(observationState)
                    .Build();

                await WriteResourceAsync(context.Observations[^1], "Observation", $"Observation ({stateName})", $"observation-{stateName}");
            }
            else
            {
                await Console.Error.WriteLineAsync($"✗ Resource type '{resourceType}' is not supported or requires a state name.");
                await Console.Error.WriteLineAsync("Supported: Patient, Observation <stateName>");
                Environment.ExitCode = 2;
                return;
            }
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("✗ Operation cancelled.");
            Environment.ExitCode = 1;
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync(verbose
                ? $"✗ Error ({ex.GetType().Name}): {ex.Message}{Environment.NewLine}{ex.StackTrace}"
                : $"✗ Error: {ex.Message}");
            Environment.ExitCode = 1;
        }

        // The patient `resource Patient` writes; `resource Observation` takes its subject from the same builder.
        PatientBuilder StandalonePatient(IFhirSchemaProvider provider)
        {
            var builder = PatientBuilderFactory.Create(provider, seed).WithClock(clock);

            if (!string.IsNullOrEmpty(firstname))
                builder.WithGivenName(firstname);

            if (!string.IsNullOrEmpty(surname))
                builder.WithFamilyName(surname);

            if (!string.IsNullOrEmpty(from))
            {
                var city = FindCity(from);
                if (city != null)
                    builder.FromCity(city);
                else
                    builder.WithCity(from);
            }

            return builder;
        }

        // Applies any edge cases to a generated resource, writes it to {fhirVersion}-{fileStem}-{id}{clock suffix}.json,
        // then writes or clears its manifest and validates it when asked.
        async Task WriteResourceAsync(ResourceJsonNode resource, string validationType, string label, string fileStem)
        {
            // Named before edge cases apply: no strategy mutates the id, and a resource without one fails before any write.
            var outputPath = OutputPath(outFolder, fhirVersion, fileStem, resource, clock);
            var manifest = edgeCaseStrategies is null
                ? null
                : new EdgeCasePipeline(seed, schemaProvider).Apply(resource, edgeCaseStrategies, includeInvalid);

            await WriteOutputAsync(outputPath, resource.SerializeToString(pretty: true), replaceExisting, cancellationToken);

            Console.WriteLine($"✓ Generated {label}: {outputPath}");

            await ReportManifestAsync(outputPath, manifest, replaceExisting, cancellationToken);

            if (validate)
                RunValidation(resource, schemaProvider, validationType, fhirVersion, includeInvalid);
        }
    }

    /// <summary>
    /// The path a generated resource is written to: <c>{fhirVersion}-{fileStem}-{id}{clock suffix}.json</c> under
    /// <paramref name="outFolder"/>. The id keeps resources of one run apart, so there is no placeholder for a missing one.
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="resource"/> has no id.</exception>
    internal static string OutputPath(string outFolder, string fhirVersion, string fileStem, ResourceJsonNode resource, TimeProvider clock)
    {
        if (string.IsNullOrEmpty(resource.Id))
        {
            throw new InvalidOperationException($"The generated {resource.ResourceType} has no id, so it has no output file name.");
        }

        return Path.Combine(outFolder, $"{fhirVersion}-{fileStem}-{resource.Id}{GenerationCliOptions.ClockSuffix(clock)}.json");
    }

    // A seeded run overwrites any file at its path. An unseeded run draws a 31-bit seed, so it refuses to replace an existing
    // resource or manifest.
    internal static async Task WriteOutputAsync(string path, string json, bool replaceExisting, CancellationToken cancellationToken)
    {
        if (replaceExisting)
        {
            await File.WriteAllTextAsync(path, json, cancellationToken);
            return;
        }

        if (File.Exists(path) || File.Exists(ManifestPath(path)))
        {
            throw new IOException($"{path} or its manifest already exists; rerun to draw a new seed, or pass that run's --seed to replace it.");
        }

        await WriteNewFileAsync(path, json, cancellationToken);
    }

    // Writes UTF-8 text (no BOM, as File.WriteAllTextAsync) to a file that must not exist yet.
    private static async Task WriteNewFileAsync(string path, string text, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text.AsMemory(), cancellationToken);
    }

    // Reports a resource's edge cases and writes their manifest beside it. A seeded run replaces the resource, so it also
    // replaces or deletes any earlier sidecar. An unseeded run created a new resource path, so it only ever creates its
    // manifest: a sidecar that appeared since its check belongs to another run, so it is left alone and reported.
    internal static async Task ReportManifestAsync(string resourcePath, MutationManifest? manifest, bool replaceExisting, CancellationToken cancellationToken)
    {
        if (manifest is null)
        {
            var manifestPath = ManifestPath(resourcePath);

            // A replaced resource must not keep the sidecar of an earlier run that applied edge cases.
            if (replaceExisting)
            {
                File.Delete(manifestPath);
            }
            else if (File.Exists(manifestPath))
            {
                await Console.Error.WriteLineAsync($"✗ {resourcePath} was written, but {manifestPath} appeared from another run and does not describe it; it was left in place.");
                Environment.ExitCode = 1;
            }

            return;
        }

        PrintEdgeCaseSummary(manifest);
        await WriteManifestSafeAsync(resourcePath, manifest, replaceExisting, cancellationToken);
    }

    private static async Task WriteManifestSafeAsync(string resourcePath, MutationManifest manifest, bool replaceExisting, CancellationToken cancellationToken)
    {
        var manifestPath = ManifestPath(resourcePath);

        // Written beside its final path, then moved into place, so a cancelled or failed write never leaves a partial manifest.
        var stagingPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, Path.GetRandomFileName());
        try
        {
            await WriteNewFileAsync(stagingPath, manifest.ToJson(), cancellationToken);
            File.Move(stagingPath, manifestPath, overwrite: replaceExisting);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Console.Error.WriteLineAsync($"✗ Resource written but manifest failed ({manifestPath}): {ex.Message}");
            Environment.ExitCode = 1;
        }
    }

    private static string ManifestPath(string resourcePath) => Path.ChangeExtension(resourcePath, null) + ".manifest.json";

    private static void PrintEdgeCaseSummary(MutationManifest manifest)
    {
        Console.WriteLine($"  Edge cases: seed={manifest.Seed}, mutations={manifest.Mutations.Count}");
        foreach (var group in manifest.Mutations.GroupBy(m => m.Category))
            Console.WriteLine($"    {group.Key}: {group.Count()}");
    }

    /// <summary>
    /// Runs FHIR schema validation and prints results. Sets <c>Environment.ExitCode = 1</c> when validation fails, unless
    /// <paramref name="includeInvalid"/> is true (invalidity was deliberately requested via --include-invalid) and the
    /// failure is about the resource rather than the validator being unable to run.
    /// </summary>
    internal static void RunValidation(ResourceJsonNode resource, IFhirSchemaProvider schemaProvider, string resourceType, string fhirVersion, bool includeInvalid)
    {
        var validationResult = ValidationHelper.ValidateResource(resource, schemaProvider);
        if (!validationResult.IsValid)
        {
            Console.Error.WriteLine($"\n⚠  Validation Issues Detected:");
            ValidationHelper.DisplayResults(validationResult, resourceType, fhirVersion, verbose: false);
            if (!includeInvalid || ValidationHelper.IsInfrastructureFailure(validationResult))
                Environment.ExitCode = 1;
        }
        else
        {
            Console.WriteLine("✓ Validation passed");
        }
    }

    /// <summary>
    /// Finds a city by name.
    /// </summary>
    internal static CityDemographics? FindCity(string cityName) =>
        DemographicsDataProvider.CreateDefault().Cities
            .FirstOrDefault(c => c.Name.Equals(cityName, StringComparison.OrdinalIgnoreCase));
}
