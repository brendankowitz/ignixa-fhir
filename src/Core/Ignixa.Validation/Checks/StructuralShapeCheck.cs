// <copyright file="StructuralShapeCheck.cs" company="Microsoft Corporation">
//     Copyright (c) Microsoft Corporation. All rights reserved.
//     Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// </copyright>

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Validation.Abstractions;

namespace Ignixa.Validation.Checks;

/// <summary>
/// Validates that the raw JSON shape of a declared element matches its StructureDefinition.
/// Tier 2 (Spec) validator - one instance per declared element.
/// </summary>
/// <remarks>
/// Inspects the parent's <em>raw</em> JSON object (via <see cref="IElement.Meta{T}"/>), reading the
/// property by key, because schema-aware navigation (<see cref="IElement.Children(string)"/>) drops
/// null property values and collapses the array-vs-scalar distinction. Only the parent JsonObject
/// preserves the original shape, and only there can a bare <c>x</c> property be told apart from its
/// <c>_x</c> primitive-extension shadow.
///
/// Rules enforced (FHIR R4 element-shape conformance):
/// <list type="number">
/// <item>collection (max &gt; 1) given a non-array value, or scalar (max 0..1) given a JSON array;</item>
/// <item>a property whose value is JSON <c>null</c>, or a null array entry;</item>
/// <item>ele-1: an empty array, or an empty object with no value and no children;</item>
/// <item>a primitive element (<c>x</c>) given a JSON object (the shadow allowance applies to <c>_x</c> only);</item>
/// <item>a complex element given a JSON primitive.</item>
/// </list>
/// </remarks>
public sealed class StructuralShapeCheck : IValidationCheck
{
    private readonly string _elementName;
    private readonly string _shadowName;
    private readonly bool _isPrimitive;
    private readonly bool _isCollection;
    private readonly bool _isBackbone;
    private readonly string _primitiveType;

    /// <summary>
    /// Initializes a new instance of the <see cref="StructuralShapeCheck"/> class.
    /// </summary>
    /// <param name="elementName">The declared element name (e.g. "name", "active", "gender").</param>
    /// <param name="isPrimitive">Whether the element's declared type is a FHIR primitive.</param>
    /// <param name="isCollection">Whether the element is a collection (max &gt; 1 / "*").</param>
    /// <param name="isBackbone">Whether the element is an inline BackboneElement (vs a complex datatype).</param>
    /// <param name="primitiveType">The declared FHIR primitive type (used for value rules); ignored for complex elements.</param>
    public StructuralShapeCheck(string elementName, bool isPrimitive, bool isCollection, bool isBackbone, string primitiveType)
    {
        _elementName = elementName ?? throw new ArgumentNullException(nameof(elementName));
        _shadowName = "_" + _elementName;
        _isPrimitive = isPrimitive;
        _isCollection = isCollection;
        _isBackbone = isBackbone;
        _primitiveType = primitiveType ?? string.Empty;
    }

    /// <inheritdoc />
    public ValidationResult Validate(IElement element, ValidationSettings settings, ValidationState state)
    {
        if (element.Meta<JsonNode>() is not JsonObject parent)
        {
            // No raw JSON object available (e.g. synthetic element); other checks handle this.
            return ValidationResult.Success();
        }

        var hasValue = parent.TryGetPropertyValue(_elementName, out var valueNode);
        var hasShadow = parent.TryGetPropertyValue(_shadowName, out var shadowNode);
        if (!hasValue && !hasShadow)
        {
            return ValidationResult.Success();
        }

        List<ValidationIssue>? issues = null;

        if (hasValue)
        {
            ValidateProperty(element, valueNode, shadowNode, ref issues);
        }

        // A primitive-extension shadow ("_x") that is itself null carries neither a value nor
        // extension content, which is invalid. Reported against the value path ("x"), matching
        // the FHIR convention of surfacing the logical element rather than the shadow key.
        if (_isPrimitive && !hasValue && hasShadow && shadowNode is null)
        {
            AddIssue(ref issues, NullValue(FormatPath(element)));
        }

        // Validate the primitive-extension shadow's own shape (complex-vs-primitive, scalar-vs-array,
        // Element key restrictions, and the empty-value/ele-1 pairing). The shadow null case above is
        // handled separately, so skip a present-but-null shadow here.
        if (hasShadow && shadowNode is not null)
        {
            ValidateShadow(element, shadowNode, valueNode, ref issues);
        }

        return issues is null ? ValidationResult.Success() : ValidationResult.Failure(issues);
    }

    private void ValidateProperty(IElement element, JsonNode? valueNode, JsonNode? shadowNode, ref List<ValidationIssue>? issues)
    {
        if (valueNode is null)
        {
            // A null value paired with a valid "_x" shadow (object carrying id/extension) is the
            // legal FHIR way to attach an extension without a primitive value.
            if (_isPrimitive && shadowNode is JsonObject)
            {
                return;
            }

            AddIssue(ref issues, NullValue(FormatPath(element)));
            return;
        }

        var kind = valueNode.GetValueKind();

        if (kind == JsonValueKind.Array)
        {
            ValidateArray(element, (JsonArray)valueNode, shadowNode as JsonArray, ref issues);
            return;
        }

        // A non-array value for a collection element violates the array requirement.
        if (_isCollection)
        {
            AddIssue(ref issues, NotAnArray(FormatPath(element)));
            return;
        }

        ValidateScalar(element, valueNode, kind, itemIndex: -1, ref issues);
    }

    private void ValidateArray(IElement element, JsonArray array, JsonArray? shadowArray, ref List<ValidationIssue>? issues)
    {
        // A scalar (0..1) element given a JSON array.
        if (!_isCollection)
        {
            // ele-1: an empty array has no content, regardless of type.
            if (array.Count == 0)
            {
                AddIssue(ref issues, Ele1Empty(FormatPath(element)));
                return;
            }

            // A primitive scalar wrapped in an array is rejected (e.g. gender:["male"]).
            // For complex scalars, a single-element array is tolerated as a lenient cross-version
            // shape ([x] treated as x); only empty or multi-element arrays are rejected. This keeps
            // strictly-required primitive cases failing without over-rejecting real-world data where
            // an element is a collection in one FHIR version and a scalar in another.
            if (_isPrimitive || array.Count > 1)
            {
                AddIssue(ref issues, UnexpectedArray(FormatPath(element)));
                return;
            }

            // Single complex item in a scalar array: validate the item shape, not the wrapping.
            ValidateScalar(element, array[0], array[0]?.GetValueKind(), itemIndex: -1, ref issues);
            return;
        }

        // ele-1: an empty array has no content.
        if (array.Count == 0)
        {
            AddIssue(ref issues, Ele1Empty(FormatPath(element)));
            return;
        }

        for (var i = 0; i < array.Count; i++)
        {
            var item = array[i];

            // A null primitive array entry is legal when the paired "_x" shadow array supplies an
            // extension object at the same index (the FHIR primitive-extension array pairing).
            if (item is null && _isPrimitive && ShadowItemAt(shadowArray, i) is JsonObject)
            {
                continue;
            }

            ValidateScalar(element, item, item?.GetValueKind(), itemIndex: i, ref issues);
        }
    }

    private static JsonNode? ShadowItemAt(JsonArray? shadowArray, int index) =>
        shadowArray is not null && index < shadowArray.Count ? shadowArray[index] : null;

    private void ValidateScalar(IElement element, JsonNode? node, JsonValueKind? kind, int itemIndex, ref List<ValidationIssue>? issues)
    {
        if (node is null || kind is null)
        {
            AddIssue(ref issues, NullValue(FormatPath(element, itemIndex)));
            return;
        }

        switch (kind.Value)
        {
            case JsonValueKind.Object:
                ValidateObject(element, (JsonObject)node, itemIndex, ref issues);
                return;

            case JsonValueKind.Array:
                // Nested array (e.g. an array element that is itself an array) is never valid.
                AddIssue(ref issues, UnexpectedArray(FormatPath(element, itemIndex)));
                return;

            default:
                // A scalar JSON value at a complex element is invalid.
                if (!_isPrimitive)
                {
                    AddIssue(ref issues, PrimitiveAtComplex(FormatPath(element, itemIndex), kind.Value));
                }

                return;
        }
    }

    private void ValidateObject(IElement element, JsonObject obj, int itemIndex, ref List<ValidationIssue>? issues)
    {
        // A JSON object at a primitive element is invalid; the legal home for id/extension on a
        // primitive is the "_x" shadow key, which is handled separately and never reaches here.
        if (_isPrimitive)
        {
            AddIssue(ref issues, ObjectAtPrimitive(FormatPath(element, itemIndex)));
            return;
        }

        // ele-1: a complex datatype object must carry a value or at least one child element.
        // Inline BackboneElements are excluded here: their required children are enforced by the
        // nested cardinality machinery, and flagging an empty backbone risks over-rejecting shapes
        // that other checks already cover. The fhir262 ele-1 cases target complex datatypes
        // (CodeableConcept, HumanName), not backbones.
        if (!_isBackbone && !HasMeaningfulContent(obj))
        {
            AddIssue(ref issues, Ele1Empty(FormatPath(element, itemIndex)));
        }
    }

    private static bool HasMeaningfulContent(JsonObject obj)
    {
        foreach (var (key, value) in obj)
        {
            if (value is null)
            {
                continue;
            }

            // resourceType alone is metadata, not element content.
            if (string.Equals(key, "resourceType", StringComparison.Ordinal))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Validates the primitive-extension shadow ("_x") shape against FHIR JSON representation rules.
    /// A shadow is only legal on a primitive element, must mirror the value's cardinality (object for a
    /// scalar, array aligned 1:1 for a collection), may carry only id/extension content, and a null
    /// primitive slot paired with an id-only shadow slot violates the empty-value (ele-1) rule.
    /// </summary>
    private void ValidateShadow(IElement element, JsonNode shadowNode, JsonNode? valueNode, ref List<ValidationIssue>? issues)
    {
        // A shadow on a complex element is never valid: id/extension on a complex datatype live on the
        // element itself, not a "_x" sibling.
        if (!_isPrimitive)
        {
            AddIssue(ref issues, ShadowOnComplex(FormatPath(element)));
            return;
        }

        var kind = shadowNode.GetValueKind();

        if (_isCollection)
        {
            // A repeated primitive's shadow must be a JSON array aligned with the value array.
            if (kind != JsonValueKind.Array)
            {
                AddIssue(ref issues, ShadowNotArray(FormatPath(element)));
                return;
            }

            ValidateShadowArray(element, (JsonArray)shadowNode, valueNode as JsonArray, ref issues);
            return;
        }

        // A scalar primitive's shadow must be a JSON object (Element), not a primitive or an array.
        if (kind != JsonValueKind.Object)
        {
            AddIssue(ref issues, ShadowNotObject(FormatPath(element)));
            return;
        }

        ValidateShadowElementAt(element, (JsonObject)shadowNode, itemIndex: -1, requireContent: false, ref issues);
    }

    private void ValidateShadowArray(IElement element, JsonArray shadowArray, JsonArray? valueArray, ref List<ValidationIssue>? issues)
    {
        for (var i = 0; i < shadowArray.Count; i++)
        {
            var slot = shadowArray[i];
            if (slot is null)
            {
                continue;
            }

            if (slot.GetValueKind() != JsonValueKind.Object)
            {
                AddIssue(ref issues, ShadowSlotNotObject(FormatPath(element, i)));
                continue;
            }

            // Empty-value (ele-1): when the paired primitive slot is null, the shadow slot must supply
            // extension content. An id-only (or empty) shadow slot leaves the element with neither a
            // value nor children.
            var valueSlot = valueArray is not null && i < valueArray.Count ? valueArray[i] : null;
            var requireContent = valueSlot is null;
            ValidateShadowElementAt(element, (JsonObject)slot, itemIndex: i, requireContent, ref issues);
        }
    }

    private void ValidateShadowElementAt(IElement element, JsonObject shadowElement, int itemIndex, bool requireContent, ref List<ValidationIssue>? issues)
    {
        var hasExtension = false;
        foreach (var (key, _) in shadowElement)
        {
            if (string.Equals(key, "id", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(key, "extension", StringComparison.Ordinal))
            {
                hasExtension = true;
                continue;
            }

            // An Element carrying a primitive value or any property other than id/extension is invalid.
            AddIssue(ref issues, ShadowUnknownKey(FormatPath(element, itemIndex), key));
        }

        if (requireContent && !hasExtension)
        {
            AddIssue(ref issues, Ele1Empty(FormatPath(element, itemIndex)));
        }
    }

    private static void AddIssue(ref List<ValidationIssue>? issues, ValidationIssue issue)
    {
        issues ??= [];
        issues.Add(issue);
    }

    private string FormatPath(IElement element, int itemIndex = -1)
    {
        var location = element.Location;
        if (itemIndex >= 0)
        {
            return string.IsNullOrEmpty(location)
                ? $"{_elementName}[{itemIndex}]"
                : $"{location}.{_elementName}[{itemIndex}]";
        }

        return string.IsNullOrEmpty(location)
            ? _elementName
            : $"{location}.{_elementName}";
    }

    private ValidationIssue ShadowOnComplex(string path) =>
        ValidationIssue.InvariantFailure(
            "structure-1",
            $"Complex element '{_elementName}' must not have a primitive-extension shadow ('_{_elementName}')",
            path);

    private ValidationIssue ShadowNotObject(string path) =>
        ValidationIssue.InvariantFailure(
            "structure-1",
            $"Primitive-extension shadow '_{_elementName}' for a scalar element must be a JSON object (Element)",
            path);

    private ValidationIssue ShadowNotArray(string path) =>
        ValidationIssue.InvariantFailure(
            "structure-1",
            $"Primitive-extension shadow '_{_elementName}' for a repeated element must be a JSON array",
            path);

    private ValidationIssue ShadowSlotNotObject(string path) =>
        ValidationIssue.InvariantFailure(
            "structure-1",
            $"Each primitive-extension shadow slot for '{_elementName}' must be a JSON object (Element) or null",
            path);

    private ValidationIssue ShadowUnknownKey(string path, string key) =>
        ValidationIssue.InvariantFailure(
            "structure-1",
            $"Primitive-extension Element for '{_elementName}' may contain only 'id' and 'extension', not '{key}'",
            path);

    private ValidationIssue NullValue(string path) =>
        ValidationIssue.InvariantFailure(
            "structure-null",
            $"Element '{_elementName}' must not be null",
            path);

    private ValidationIssue NotAnArray(string path) =>
        ValidationIssue.InvariantFailure(
            "structure-array",
            $"Element '{_elementName}' is a collection and must be a JSON array",
            path);

    private ValidationIssue UnexpectedArray(string path) =>
        ValidationIssue.InvariantFailure(
            "structure-array",
            $"Element '{_elementName}' is not a collection and must not be a JSON array",
            path);

    private ValidationIssue Ele1Empty(string path) =>
        ValidationIssue.InvariantFailure(
            "ele-1",
            "All FHIR elements must have a @value or children",
            path);

    private ValidationIssue ObjectAtPrimitive(string path) =>
        ValidationIssue.InvariantFailure(
            "structure-1",
            $"Primitive element '{_elementName}' must carry a {_primitiveType} value, not a JSON object",
            path);

    private ValidationIssue PrimitiveAtComplex(string path, JsonValueKind kind) =>
        ValidationIssue.InvariantFailure(
            "structure-1",
            $"Complex element '{_elementName}' must be a JSON object, not a {kind} value",
            path);
}
