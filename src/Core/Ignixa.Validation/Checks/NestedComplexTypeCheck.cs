// <copyright file="NestedComplexTypeCheck.cs" company="Microsoft Corporation">
//     Copyright (c) Microsoft Corporation. All rights reserved.
//     Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// </copyright>

using Ignixa.Abstractions;
using Ignixa.Validation.Abstractions;

namespace Ignixa.Validation.Checks;

/// <summary>
/// Validates nested complex types (BackboneElement, complex datatypes) by recursively
/// applying schemas to array elements or child objects.
/// Tier 2 (Spec) validator - validates structure and cardinality of nested elements.
/// </summary>
/// <remarks>
/// This check enables validation of nested structures like:
/// - AuditEvent.agent[] (BackboneElement array)
/// - Patient.address[] (Address complex datatype)
/// - Patient.contact (ContactPoint complex datatype)
///
/// For each nested element, applies the full schema validation (required fields,
/// cardinality, types, invariants) to ensure nested properties meet FHIR requirements.
/// </remarks>
public class NestedComplexTypeCheck : IValidationCheck
{
    /// <summary>
    /// Gets the name of the element containing nested types (e.g., "agent", "address").
    /// </summary>
    internal string ElementName { get; }

    private readonly string _shadowName;

    /// <summary>
    /// Gets a value indicating whether this element is a collection (array).
    /// </summary>
    internal bool IsCollection { get; }

    /// <summary>
    /// Gets the pre-built validation schema for the nested type.
    /// </summary>
    internal ValidationSchema NestedSchema { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="NestedComplexTypeCheck"/> class.
    /// </summary>
    /// <param name="elementName">The name of the element containing nested types (e.g., "agent", "address").</param>
    /// <param name="isCollection">Whether this element is a collection (array).</param>
    /// <param name="nestedSchema">The pre-built validation schema for the nested type.</param>
    /// <exception cref="ArgumentNullException">Thrown if elementName or nestedSchema is null.</exception>
    public NestedComplexTypeCheck(string elementName, bool isCollection, ValidationSchema nestedSchema)
    {
        ElementName = elementName ?? throw new ArgumentNullException(nameof(elementName));
        _shadowName = $"_{elementName}";
        IsCollection = isCollection;
        NestedSchema = nestedSchema ?? throw new ArgumentNullException(nameof(nestedSchema));
    }

    /// <summary>
    /// Validates nested complex type elements by applying the nested schema to each element.
    /// </summary>
    /// <param name="element">The element to validate.</param>
    /// <param name="settings">Validation settings.</param>
    /// <param name="state">Current validation state.</param>
    /// <returns>A validation result indicating success or failure of nested element validation.</returns>
    public ValidationResult Validate(IElement element, ValidationSettings settings, ValidationState state)
    {
        // Get all instances of this element (may be array)
        // Never a choice element (those nest through ChoiceVariantNestedCheck), so the exact name decides absence.
        if (RawMembers.CertainlyAbsent(element, ElementName, _shadowName))
        {
            return ValidationResult.Success();
        }

        var elementNodes = element.Children(ElementName);

        if (elementNodes.Count == 0)
        {
            // No elements to validate - cardinality checks handle missing/empty collections
            return ValidationResult.Success();
        }

        if (!state.TryDescend(out var descended))
        {
            return new ValidationResult(
                isValid: true,
                issues: new[] { ValidationIssue.NestingLimitExceeded(state.Location.InstancePath, ElementName) });
        }

        // Nested issues are collected regardless of the nested result's validity. Gating on
        // !IsValid would discard every non-failing Warning raised below the root - including the
        // ones FhirPathInvariantCheck emits when the engine refuses to evaluate a constraint, which
        // exist precisely to be reported without failing the resource.
        List<ValidationIssue>? issues = null;
        var isValid = true;

        // If this is a collection, validate each element with index
        if (IsCollection)
        {
            for (int i = 0; i < elementNodes.Count; i++)
            {
                var elementNode = elementNodes[i];
                var nestedState = descended.WithIndexedLocation(ElementName, i);

                // Validate nested element using the nested schema
                var nestedResult = NestedSchema.Validate(elementNode, settings, nestedState);
                if (nestedResult.Issues.Count > 0)
                {
                    issues ??= [];
                    issues.AddRange(nestedResult.Issues);
                    isValid &= nestedResult.IsValid;
                }
                else if (!nestedResult.IsValid)
                {
                    issues ??= [];
                    issues.AddRange(nestedResult.IssuesOrSynthesizedFailure(
                        elementNode.Location, $"'{ElementName}[{i}]' ({NestedSchema.ResourceType})"));
                    isValid = false;
                }
            }
        }
        else
        {
            // Single nested object
            var elementNode = elementNodes[0];
            var nestedState = descended.WithLocation(ElementName);

            // Validate nested element using the nested schema
            var nestedResult = NestedSchema.Validate(elementNode, settings, nestedState);
            if (nestedResult.Issues.Count > 0)
            {
                issues ??= [];
                issues.AddRange(nestedResult.Issues);
                isValid &= nestedResult.IsValid;
            }
            else if (!nestedResult.IsValid)
            {
                issues ??= [];
                issues.AddRange(nestedResult.IssuesOrSynthesizedFailure(
                    elementNode.Location, $"'{ElementName}' ({NestedSchema.ResourceType})"));
                isValid = false;
            }
        }

        return issues is null ? ValidationResult.Success() : new ValidationResult(isValid, issues);
    }
}
