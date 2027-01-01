// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.Validation.Abstractions;

namespace Ignixa.Validation.Checks;

/// <summary>
/// Validates that a <c>Reference</c> element points at a resource type its definition allows
/// (<c>ElementDefinition.type.targetProfile</c>, the core definition's or a profile's), and that a <c>Reference.type</c> agrees
/// with the reference it qualifies. Spec tier; not run at Minimal or Compatibility depth.
/// </summary>
/// <remarks>
/// <para>
/// The referenced resource's type is told, in order, from: a contained resource a <c>#id</c> names; an entry of the
/// enclosing Bundle or Parameters; a relative
/// <c>Type/id</c> (optionally <c>/_history/vid</c>); an absolute http(s) URL ending in <c>Type/id</c>, where the id need not be
/// a FHIR id (another server's <c>abc_def</c>) but a page (<c>.html</c>), a query, a fragment or an id longer than 64
/// characters is not a resource reference. When it is told and <c>Reference.type</c> names another type, the reference is
/// <c>reference-type-mismatch</c>. The type checked against the allowed ones is the reference's own, else <c>Reference.type</c>.
/// </para>
/// <para>
/// A conditional reference (<c>Type?criteria</c>) is a reference to its type. A bare <c>#</c> is the container: the
/// containing resource from a contained one, else the resource itself.
/// </para>
/// <para>
/// A reference whose type cannot be told (an unresolved urn, an identifier only, a logical reference), one with only a
/// display, and every reference at an element whose target profile is not loaded are reported as a non-failing
/// <c>reference-target-unchecked</c> information issue, never passed: no validator can check them without the target.
/// </para>
/// </remarks>
internal sealed partial class ReferenceTargetCheck : IValidationCheck
{
    private const string CorePrefix = "http://hl7.org/fhir/StructureDefinition/";

    private readonly string _elementName;
    private readonly string _shadowName;
    private readonly IReadOnlySet<string> _allowed;
    private readonly IReadOnlyList<string> _unloadedTargetProfiles;
    private readonly Func<string, bool> _isResourceType;
    private readonly string _allowedText;
    private readonly string? _within;

    /// <param name="elementName">The concrete element name (<c>subject</c>, <c>valueReference</c>).</param>
    /// <param name="allowed">The resource types the element allows; not empty.</param>
    /// <param name="unloadedTargetProfiles">Target profiles whose resource type cannot be told because they are not loaded.</param>
    /// <param name="isResourceType">Whether a name is a resource type of the FHIR version.</param>
    /// <param name="within">
    /// The child holding the Reference, for an element that wraps one (<c>reference</c> of a CodeableReference); null when the
    /// element is itself the Reference.
    /// </param>
    public ReferenceTargetCheck(string elementName, IReadOnlySet<string> allowed, IReadOnlyList<string> unloadedTargetProfiles, Func<string, bool> isResourceType, string? within = null)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        ArgumentNullException.ThrowIfNull(allowed);
        ArgumentNullException.ThrowIfNull(unloadedTargetProfiles);
        ArgumentNullException.ThrowIfNull(isResourceType);
        if (allowed.Count == 0 && unloadedTargetProfiles.Count == 0)
        {
            throw new ArgumentException("A reference target check needs an allowed type or an unloaded target profile.", nameof(allowed));
        }

        _elementName = elementName;
        _shadowName = $"_{elementName}";
        _allowed = allowed;
        _unloadedTargetProfiles = unloadedTargetProfiles;
        _isResourceType = isResourceType;
        _allowedText = string.Join(", ", allowed.Order(StringComparer.Ordinal));
        _within = within;
    }

    /// <inheritdoc />
    public ValidationResult Validate(IElement element, ValidationSettings settings, ValidationState state)
    {
        if (settings.Depth is ValidationDepth.Minimal or ValidationDepth.Compatibility)
        {
            return ValidationResult.Success();
        }

        // The element name is always concrete (never a choice base name), so the raw JSON decides absence.
        if (RawMembers.CertainlyAbsent(element, _elementName, _shadowName))
        {
            return ValidationResult.Success();
        }

        IReadOnlyList<IElement> references = _within is { } inner
            ? [.. element.Children(_elementName).SelectMany(wrapper => wrapper.Children(inner))]
            : element.Children(_elementName);
        if (references.Count == 0)
        {
            return ValidationResult.Success();
        }

        var issues = new List<ValidationIssue>();
        var lookup = new Lookup(state);
        foreach (var reference in references)
        {
            Check(reference, settings, lookup, issues);
        }

        return issues.Count == 0
            ? ValidationResult.Success()
            : new ValidationResult(!issues.Any(issue => issue.Severity == IssueSeverity.Error), issues);
    }

    private void Check(IElement reference, ValidationSettings settings, Lookup lookup, List<ValidationIssue> issues)
    {
        string location = reference.Location;
        string? written = reference.Children("reference") is [{ Value: string text }, ..] ? text : null;
        string? own = string.IsNullOrEmpty(written) ? null : TypeOfReference(written, location, settings, lookup);
        string? declared = reference.Children("type") is [{ Value: string type }, ..] ? TypeName(type) : null;
        if (own is not null && declared is not null && own != declared)
        {
            issues.Add(ValidationIssue.FromTemplate(IssueSeverity.Error, "reference-type-mismatch", location, IssueTemplates.ReferenceTypeMismatch, own, declared));
        }

        if (_unloadedTargetProfiles.Count > 0)
        {
            issues.Add(ValidationIssue.FromTemplate(IssueSeverity.Information, "reference-target-unchecked", location, IssueTemplates.ReferenceTargetProfileNotLoaded, _unloadedTargetProfiles[0]));
            return;
        }

        string? target = own ?? declared;
        if (target is null)
        {
            bool displayOnly = written is null && reference.Children("identifier").Count == 0 && reference.Children("display").Count > 0;
            issues.Add(ValidationIssue.FromTemplate(
                IssueSeverity.Information,
                "reference-target-unchecked",
                location,
                displayOnly ? IssueTemplates.ReferenceTargetDisplayOnly : IssueTemplates.ReferenceTargetUndeterminable,
                _allowedText));
            return;
        }

        if (!_allowed.Contains(target))
        {
            issues.Add(ValidationIssue.FromTemplate(IssueSeverity.Error, "reference-target-type", location, IssueTemplates.ReferenceTargetType, target, _allowedText));
        }
    }

    /// <summary>The resource type <paramref name="written"/> names, or null when it cannot be told.</summary>
    private string? TypeOfReference(string written, string location, ValidationSettings settings, Lookup lookup)
    {
        if (written.StartsWith('#'))
        {
            // A bare "#" names the container (R4 references.html): from a contained resource, the resource containing it;
            // from a resource that is not contained, that resource itself.
            var target = written.Length > 1 ? lookup.Index.Resolve(written, location)
                : lookup.IsContained ? lookup.Index.ResolveContainerScope(lookup.Resource)
                : lookup.Resource;
            return target?.InstanceType is { } containedType && _isResourceType(containedType) ? containedType : null;
        }

        if (lookup.InContainer && lookup.Index.Resolve(written, location)?.InstanceType is { } entryType && _isResourceType(entryType))
        {
            return entryType;
        }

        if (TryMatchRelative(written, settings.MaxResourceIdLength, out string? relativeType))
        {
            return Known(relativeType);
        }

        // A conditional reference (Type?criteria) names its type before the query.
        Match conditional = Conditional().Match(written);
        if (conditional.Success)
        {
            return Known(conditional.Groups["type"].Value);
        }

        return Uri.TryCreate(written, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https"
            ? TypeOfUrl(uri, settings.MaxResourceIdLength)
            : null;
    }

    /// <summary>
    /// An absolute URL's type: the segment before the id, or before <c>id/_history/vid</c>, when the URL can name a resource
    /// at all (no query, fragment or page, an id and optional version id of at most <paramref name="maxResourceIdLength"/> characters).
    /// </summary>
    private string? TypeOfUrl(Uri uri, int maxResourceIdLength)
    {
        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool hasHistory = segments.Length >= 4 && segments[^2] == "_history";
        int typeIndex = hasHistory ? segments.Length - 4 : segments.Length - 2;
        return typeIndex >= 0
            && uri.Query.Length == 0
            && uri.Fragment.Length == 0
            && PlausibleId(segments[typeIndex + 1], maxResourceIdLength)
            && (!hasHistory || PlausibleId(segments[^1], maxResourceIdLength))
            ? Known(segments[typeIndex])
            : null;
    }

    private static bool PlausibleId(string segment, int maxResourceIdLength) =>
        segment.Length <= maxResourceIdLength
        && !segment.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
        && !segment.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>Reference.type</c>: a resource type name, or the core StructureDefinition url of one.</summary>
    private string? TypeName(string declared) =>
        Known(declared.StartsWith(CorePrefix, StringComparison.Ordinal) ? declared[CorePrefix.Length..] : declared);

    private string? Known(string type) => _isResourceType(type) ? type : null;

    private static bool TryMatchRelative(string written, int maxResourceIdLength, [NotNullWhen(true)] out string? resourceType)
    {
        resourceType = null;
        ReadOnlySpan<char> span = written.AsSpan();

        int firstSlash = span.IndexOf('/');
        if (firstSlash < 2 || firstSlash > 64)
        {
            return false;
        }

        if (!IsValidResourceTypeName(span[..firstSlash]))
        {
            return false;
        }

        ReadOnlySpan<char> remainder = span[(firstSlash + 1)..];
        int secondSlash = remainder.IndexOf('/');
        if (secondSlash < 0)
        {
            if (!FhirIdValidator.IsValid(remainder, maxResourceIdLength))
            {
                return false;
            }

            resourceType = written[..firstSlash];
            return true;
        }

        if (!FhirIdValidator.IsValid(remainder[..secondSlash], maxResourceIdLength))
        {
            return false;
        }

        const string HistoryPrefix = "_history/";
        ReadOnlySpan<char> historyPart = remainder[(secondSlash + 1)..];
        if (!historyPart.StartsWith(HistoryPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (!FhirIdValidator.IsValid(historyPart[HistoryPrefix.Length..], maxResourceIdLength))
        {
            return false;
        }

        resourceType = written[..firstSlash];
        return true;
    }

    private static bool IsValidResourceTypeName(ReadOnlySpan<char> typeSpan)
    {
        if (typeSpan.Length < 2 || typeSpan.Length > 64 || !char.IsAsciiLetterUpper(typeSpan[0]))
        {
            return false;
        }

        for (int i = 1; i < typeSpan.Length; i++)
        {
            if (!char.IsAsciiLetter(typeSpan[i]))
            {
                return false;
            }
        }

        return true;
    }

    // A conditional reference: Type?search-criteria.
    [GeneratedRegex("^(?<type>[A-Z][A-Za-z]{1,63})\\?.+$")]
    private static partial Regex Conditional();

    /// <summary>
    /// The reference index for one validation of the check, fetched only when a reference needs it: over the Bundle or
    /// Parameters whose entry is being validated, else over the resource validation is rooted at. This check builds each
    /// index once per run (<see cref="ValidationState.GlobalState.ReferenceIndexFor"/>), so a Bundle is not re-indexed per
    /// Reference; <see cref="ReferenceResolutionCheck"/> still builds its own.
    /// </summary>
    private sealed class Lookup(ValidationState state)
    {
        public IElement Resource => state.Scope.Resource;

        public bool IsContained => !ReferenceEquals(state.Scope.Resource, state.Scope.RootResource);

        public bool InContainer => state.EnclosingContainer is not null || state.Scope.RootResource.InstanceType is "Bundle" or "Parameters";

        public ReferenceIndex Index => state.Global.ReferenceIndexFor(state.EnclosingContainer ?? state.Scope.RootResource);
    }
}
