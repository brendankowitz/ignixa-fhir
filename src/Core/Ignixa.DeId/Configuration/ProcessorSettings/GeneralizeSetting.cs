// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation.
// Copyright (c) Ignixa Contributors.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Text.Json;
using System.Text.Json.Nodes;
using EnsureThat;
using Ignixa.FhirPath.Parser;
using Ignixa.DeId.Exceptions;

namespace Ignixa.DeId.Configuration.ProcessorSettings;

/// <summary>
/// Settings for the generalize processor, including FHIRPath case expressions and fallback behavior.
/// </summary>
public class GeneralizeSetting
{
    public JsonObject Cases { get; set; } = [];
    public GeneralizationOtherValuesOperation OtherValues { get; set; }

    private static readonly FhirPathParser Parser = new();

    public static GeneralizeSetting CreateFromRuleSettings(Dictionary<string, object> ruleSettings)
    {
        EnsureArg.IsNotNull(ruleSettings);

        var cases = ParseCases(ruleSettings);

        if (!Enum.TryParse<GeneralizationOtherValuesOperation>(
                ruleSettings.GetValueOrDefault(RuleKeys.OtherValues)?.ToString(), true, out var otherValues))
        {
            otherValues = GeneralizationOtherValuesOperation.Redact;
        }

        return new GeneralizeSetting
        {
            OtherValues = otherValues,
            Cases = cases
        };
    }

    public static void ValidateRuleSettings(Dictionary<string, object> ruleSettings)
    {
        if (ruleSettings is null)
        {
            throw new ConfigurationException("Generalize rule should not be null.");
        }

        if (!ruleSettings.ContainsKey(Constants.PathKey))
        {
            throw new ConfigurationException("Missing path in FHIR path rule config.");
        }

        if (!ruleSettings.ContainsKey(Constants.MethodKey))
        {
            throw new ConfigurationException("Missing method in FHIR path rule config.");
        }

        if (!ruleSettings.ContainsKey(RuleKeys.Cases))
        {
            throw new ConfigurationException("Missing cases in FHIR path rule config.");
        }

        ValidateCases(ruleSettings);

        var supportedOtherValuesOperations = Enum.GetNames(typeof(GeneralizationOtherValuesOperation))
            .ToHashSet(StringComparer.InvariantCultureIgnoreCase);
        if (ruleSettings.TryGetValue(RuleKeys.OtherValues, out var otherValues) &&
            !supportedOtherValuesOperations.Contains(otherValues?.ToString() ?? string.Empty))
        {
            throw new ConfigurationException($"OtherValues setting is invalid at {otherValues}.");
        }
    }

    private static JsonObject ParseCases(Dictionary<string, object> ruleSettings)
    {
        var casesText = ruleSettings.GetValueOrDefault(RuleKeys.Cases)?.ToString();
        if (string.IsNullOrWhiteSpace(casesText))
        {
            throw new ConfigurationException("Generalize cases must be a JSON object, but none was given.");
        }

        try
        {
            return JsonNode.Parse(casesText) as JsonObject
                ?? throw new ConfigurationException("Generalize cases must be a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new ConfigurationException("Invalid JSON in Generalize cases.", ex);
        }
    }

    private static void ValidateCases(Dictionary<string, object> ruleSettings)
    {
        foreach (var (key, value) in ParseCases(ruleSettings))
        {
            try
            {
                Parser.Parse(key);
                Parser.Parse(value?.ToString() ?? string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new ConfigurationException($"Invalid cases expression {key}: {value}", ex);
            }
        }
    }
}
