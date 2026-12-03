// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Identifies the patient a corpus resource belongs to, as a 64-bit hash of the patient's logical id, so analyzers count
/// distinct patients without keeping row-level identifiers. A Patient is keyed by its own <c>id</c>; any other resource
/// by <c>subject.reference</c>, else <c>patient.reference</c>, when that reference is relative or absolute
/// <c>[base/]Patient/&lt;id&gt;[/_history/&lt;version&gt;]</c>. Other references (<c>urn:uuid:</c>, contained, a Group
/// subject) name no patient.
/// </summary>
/// <remarks>Distinct ids collide with probability about n²/2⁶⁵: below 10⁻⁷ for a million patients.</remarks>
internal static class PatientKeys
{
    private const string PatientType = "Patient";
    private const ulong Seed = 0x7061_7469_656E_7473; // "patients"

    /// <summary>Gets the patient key of <paramref name="resource"/>, a FHIR resource object.</summary>
    public static bool TryGet(JsonElement resource, out ulong key)
    {
        string? id = resource.TryGetProperty("resourceType", out JsonElement type) && type.ValueEquals(PatientType)
            ? FhirReference.StringProperty(resource, "id")
            : FhirReference.IdOf(ReferenceOf(resource, "subject") ?? ReferenceOf(resource, "patient"), PatientType);
        key = id is { Length: > 0 } ? StableHash.Hash64(id, Seed) : 0;
        return id is { Length: > 0 };
    }

    private static string? ReferenceOf(JsonElement resource, string property) =>
        resource.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Object
            ? FhirReference.StringProperty(value, "reference")
            : null;
}
