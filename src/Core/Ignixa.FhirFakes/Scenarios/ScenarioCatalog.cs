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
    /// Attribute-bag key under which <c>Invoke</c> records the scenario's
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
    /// Gets all discovered scenarios, across this library's assembly and every registered assembly, in discovery order:
    /// this library's scenarios first, then registered assemblies in registration order. Scenarios that share an id
    /// (case-insensitively) are all listed; <see cref="Find"/> and invocation by id use the first discovered.
    /// </summary>
    [SuppressMessage("Design", "CA1024:Use properties where appropriate", Justification = "Backs reflection-based discovery; a method conveys the work performed and matches ObservationStateCatalog.GetNames.")]
    public static IReadOnlyList<DiscoveredScenario> GetAll() => Discover();

    /// <summary>
    /// Finds a scenario by id (case-insensitive). Returns <see langword="null"/> if no scenario matches —
    /// this is expected control flow for an unknown id, not an error. When several scenarios share an id, the first
    /// discovered wins: this library's scenarios are discovered first, then registered assemblies in registration
    /// order.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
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
    /// sentinel through. Generates with the options of an enclosing invocation, or else seed 0 and
    /// <see cref="FakeClock.Reference"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="scenario"/> or <paramref name="schemaProvider"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An override has a value the parameter's type cannot accept (including
    /// <see langword="null"/> for a non-nullable value type), or two override names differ only by case.</exception>
    /// <exception cref="ScenarioInvocationException">
    /// The scenario's factory method threw during invocation (the original exception is available via
    /// <see cref="Exception.InnerException"/>), or returned <see langword="null"/>.
    /// </exception>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = "Shipped before the options overloads; making its optional parameter required would break callers. Calls that omit the third argument or pass null for it still bind here, because C# prefers the candidate that needs no default arguments.")]
    public static ScenarioContext Invoke(
        DiscoveredScenario scenario,
        IFhirSchemaProvider schemaProvider,
        IReadOnlyDictionary<string, object?>? parameterOverrides = null) =>
        Invoke(scenario, schemaProvider, AmbientGenerationOptions.Current ?? FakeGenerationOptions.Default, parameterOverrides);

    /// <summary>
    /// Invokes a discovered scenario like <see cref="Invoke(DiscoveredScenario, IFhirSchemaProvider, IReadOnlyDictionary{string, object?}?)"/>,
    /// generating with <paramref name="options"/>: every <see cref="ScenarioBuilder"/>, <see cref="ScenarioContext"/>,
    /// <see cref="Lifecycle.PatientLifecycleGenerator"/> and <see cref="Population.PopulationGenerator"/> the scenario uses
    /// without explicit options takes this seed and clock, and all of them key their ids under
    /// <see cref="DiscoveredScenario.Id"/>, so differently identified scenarios never share generated ids under one seed
    /// even when their builders are unnamed. An explicit seed or options the scenario passes are kept.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="scenario"/>, <paramref name="schemaProvider"/> or
    /// <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An override has a value the parameter's type cannot accept (including
    /// <see langword="null"/> for a non-nullable value type), or two override names differ only by case.</exception>
    /// <exception cref="ScenarioInvocationException">
    /// The scenario's factory method threw during invocation (the original exception is available via
    /// <see cref="Exception.InnerException"/>), or returned <see langword="null"/>.
    /// </exception>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Not ambiguous: a positional null third argument converts to both FakeGenerationOptions and the overrides dictionary, and C# breaks the tie in favour of the shipped overload because this one would need a default argument; existing calls therefore keep compiling and binding as before.")]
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

        object? result;
        try
        {
            using var ambient = AmbientGenerationOptions.Use(options, "catalog:" + scenario.Id);
            result = scenario.Method.Invoke(null, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw new ScenarioInvocationException(
                $"Scenario '{scenario.Id}' threw during invocation: {ex.InnerException.Message}", ex.InnerException);
        }

        if (result is not ScenarioContext context)
        {
            var message = $"Scenario '{scenario.Id}' returned null instead of a ScenarioContext.";
            throw new ScenarioInvocationException(message, new InvalidOperationException(message));
        }

        if (scenario.Domain is { } domain)
        {
            context.SetAttribute(ClinicalDomainAttributeKey, domain);
        }

        return context;
    }

    private static IReadOnlyList<DiscoveredScenario> Discover() => Discover(Registry.Snapshot());

    /// <summary>
    /// Discovers the scenarios in <paramref name="assemblies"/>, in assembly order.
    /// </summary>
    internal static IReadOnlyList<DiscoveredScenario> Discover(IEnumerable<Assembly> assemblies)
    {
        var scenarios = new List<DiscoveredScenario>();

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

}
