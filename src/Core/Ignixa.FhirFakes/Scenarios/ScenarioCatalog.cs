// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios.Predefined;

namespace Ignixa.FhirFakes.Scenarios;

/// <summary>
/// Discovers and invokes predefined FHIR scenarios by convention: public static extension methods on
/// types in a <c>*.Scenarios.Predefined</c> namespace whose first parameter is
/// <see cref="IFhirSchemaProvider"/> and that return <see cref="ScenarioContext"/>. A leading "Get" is
/// stripped from the method name to form the scenario id (e.g. "GetDiabeticPatient" -> "DiabeticPatient").
/// Scans this library's own assembly plus any assembly registered via <see cref="RegisterAssembly"/>, so a
/// downstream consumer can ship private scenarios discoverable through this same catalog.
/// </summary>
/// <remarks>
/// Unlike <see cref="States.ObservationStateCatalog"/>, discovery here is scoped by namespace suffix
/// rather than scanning every public type. A required <see cref="IFhirSchemaProvider"/> first
/// parameter alone isn't a distinctive enough shape to exclude unrelated helper methods, so the
/// namespace convention keeps discovery confined to intentional scenario packs. ObservationState
/// factories don't need this because their shape (zero required parameters, keyed by method name) is
/// already distinctive enough on its own.
/// </remarks>
public static class ScenarioCatalog
{
    private static readonly AssemblyRegistry Registry = new(typeof(DiabeticPatientScenario).Assembly);

    /// <summary>
    /// Attribute-bag key under which <see cref="Invoke"/> records the scenario's
    /// <see cref="DiscoveredScenario.Domain"/> on the returned <see cref="ScenarioContext"/>.
    /// Read via <c>context.GetAttribute&lt;ClinicalDomain&gt;(ScenarioCatalog.ClinicalDomainAttributeKey)</c>.
    /// </summary>
    public const string ClinicalDomainAttributeKey = "clinicalDomain";

    /// <summary>
    /// Registers an additional assembly to scan for predefined scenarios. Idempotent — registering
    /// the same assembly more than once has no additional effect. Scenarios in the registered assembly
    /// follow the same convention as this library's own scenarios: a public static type in a namespace
    /// ending in <c>.Scenarios.Predefined</c> (the namespace need not be under <c>Ignixa.FhirFakes</c> —
    /// it is matched by suffix, not by owning assembly).
    /// </summary>
    public static void RegisterAssembly(Assembly assembly) => Registry.Register(assembly);

    /// <summary>
    /// Gets all discovered scenarios, across this library's assembly and every registered assembly.
    /// </summary>
    /// <exception cref="InvalidOperationException">Two discovered scenarios share an id (case-insensitively).</exception>
    [SuppressMessage("Design", "CA1024:Use properties where appropriate", Justification = "Backs reflection-based discovery; a method conveys the work performed and matches ObservationStateCatalog.GetNames.")]
    public static IReadOnlyList<DiscoveredScenario> GetAll() => Discover();

    /// <summary>
    /// Finds a scenario by id (case-insensitive). Returns <see langword="null"/> if no scenario matches —
    /// this is expected control flow for an unknown id, not an error.
    /// </summary>
    /// <exception cref="InvalidOperationException">Two discovered scenarios share an id (case-insensitively).</exception>
    public static DiscoveredScenario? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Discover().FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Invokes a discovered scenario's factory method, applying <paramref name="parameterOverrides"/>
    /// (matched by parameter name) over the method's own default values. A parameter with neither an
    /// override nor a default falls back to a type-appropriate value (0 for <see langword="int"/>, false
    /// for <see langword="bool"/>, null otherwise) instead of passing reflection's uninitialized
    /// sentinel through.
    /// </summary>
    /// <exception cref="ScenarioInvocationException">
    /// The scenario's factory method itself threw during invocation. The original exception is available
    /// via <see cref="Exception.InnerException"/>.
    /// </exception>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = "Shipped before the options overloads; making its optional parameter required would break callers, and RS0026 keeps the overloads unambiguous.")]
    public static ScenarioContext Invoke(
        DiscoveredScenario scenario,
        IFhirSchemaProvider schemaProvider,
        IReadOnlyDictionary<string, object?>? parameterOverrides = null) =>
        Invoke(scenario, schemaProvider, AmbientGenerationOptions.Current ?? FakeGenerationOptions.Default, parameterOverrides);

    /// <summary>
    /// Invokes a discovered scenario like <see cref="Invoke(DiscoveredScenario, IFhirSchemaProvider, IReadOnlyDictionary{string, object?}?)"/>,
    /// generating with <paramref name="options"/>: every <see cref="ScenarioBuilder"/> the scenario creates without
    /// explicit options uses this seed and clock, and every builder it creates keys its ids under
    /// <see cref="DiscoveredScenario.Id"/>, so two scenarios never share ids under one seed even when their builders
    /// are unnamed.
    /// </summary>
    /// <exception cref="ScenarioInvocationException">
    /// The scenario's factory method itself threw during invocation. The original exception is available
    /// via <see cref="Exception.InnerException"/>.
    /// </exception>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "A call passing null as the third argument binds to the shipped overload, which needs no default argument, so existing calls keep compiling.")]
    public static ScenarioContext Invoke(
        DiscoveredScenario scenario,
        IFhirSchemaProvider schemaProvider,
        FakeGenerationOptions options,
        IReadOnlyDictionary<string, object?>? parameterOverrides = null)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(schemaProvider);
        ArgumentNullException.ThrowIfNull(options);

        var args = ScenarioParameterBinder.BuildArguments(scenario.Id, scenario.Method, parameterOverrides, "parameterOverrides", schemaProvider);

        ScenarioContext context;
        try
        {
            using var ambient = AmbientGenerationOptions.Use(options, "catalog:" + scenario.Id);
            context = (ScenarioContext)scenario.Method.Invoke(null, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw new ScenarioInvocationException(
                $"Scenario '{scenario.Id}' threw during invocation: {ex.InnerException.Message}", ex.InnerException);
        }

        if (scenario.Domain is { } domain)
        {
            context.SetAttribute(ClinicalDomainAttributeKey, domain);
        }

        return context;
    }

    private static IReadOnlyList<DiscoveredScenario> Discover() => Discover(Registry.Snapshot());

    /// <summary>
    /// Discovers the scenarios in <paramref name="assemblies"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Two scenarios share an id (compared like <see cref="Find"/>); an id
    /// must name one scenario, since <see cref="Invoke(DiscoveredScenario, IFhirSchemaProvider, FakeGenerationOptions, IReadOnlyDictionary{string, object?}?)"/>
    /// keys the generated ids by it. The message names both factory methods.</exception>
    internal static IReadOnlyList<DiscoveredScenario> Discover(IEnumerable<Assembly> assemblies)
    {
        var scenarios = new List<DiscoveredScenario>();
        var byId = new Dictionary<string, MethodInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var assembly in assemblies)
        {
            var scenarioTypes = assembly.GetTypes()
                .Where(t => t.Namespace is not null
                    && t.Namespace.EndsWith(".Scenarios.Predefined", StringComparison.Ordinal)
                    && t.IsClass && t.IsPublic);

            foreach (var type in scenarioTypes)
            {
                var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Where(m => m.ReturnType == typeof(ScenarioContext));

                foreach (var method in methods)
                {
                    var parameters = method.GetParameters();
                    if (parameters.Length == 0 || parameters[0].ParameterType != typeof(IFhirSchemaProvider))
                        continue;

                    var attribute = method.GetCustomAttribute<ScenarioAttribute>();
                    var id = attribute?.Id
                        ?? (method.Name.StartsWith("Get", StringComparison.Ordinal) ? method.Name["Get".Length..] : method.Name);

                    if (!byId.TryAdd(id, method))
                    {
                        throw new InvalidOperationException(
                            $"Scenario id '{id}' is declared by both {FactoryName(byId[id])} and {FactoryName(method)}; " +
                            "scenario ids are compared case-insensitively and must be unique across the catalog. " +
                            "Rename one factory or give it a distinct [Scenario(Id = ...)].");
                    }

                    scenarios.Add(new DiscoveredScenario
                    {
                        Id = id,
                        Category = attribute?.Category,
                        Title = attribute?.Title ?? ScenarioParameterBinder.Humanize(id),
                        Description = attribute?.Description,
                        Parameters = parameters.Skip(1).Select(ScenarioParameterBinder.BuildParameter).ToList(),
                        Domain = attribute is null || attribute.Domain == ClinicalDomain.Unspecified ? null : attribute.Domain,
                        Method = method,
                    });
                }
            }
        }

        return scenarios;
    }

    private static string FactoryName(MethodInfo method) =>
        $"{method.DeclaringType?.FullName}.{method.Name} ({method.Module.Assembly.GetName().Name})";
}
