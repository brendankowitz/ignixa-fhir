// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// The static table of every <see cref="ResourceKind"/> and its naming facts.
/// </summary>
public static class ResourceKinds
{
    private static readonly ImmutableArray<ResourceKindInfo> Kinds = [.. Enum.GetValues<ResourceKind>().Select(Describe)];

    /// <summary>
    /// Gets every kind, in enum (and therefore dependency) order; <c>All[(int)kind].Kind == kind</c>.
    /// </summary>
    public static IReadOnlyList<ResourceKindInfo> All { get; } = Kinds;

    /// <summary>
    /// Gets the naming facts for <paramref name="kind"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a defined value.</exception>
    public static ResourceKindInfo Get(ResourceKind kind)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)kind, (uint)Kinds.Length, nameof(kind));
        return Kinds[(int)kind];
    }

    /// <summary>
    /// Finds a kind by its exact (case-sensitive) PascalCase <see cref="ResourceKindInfo.Name"/>.
    /// </summary>
    public static bool TryGetByName(string name, [MaybeNullWhen(false)] out ResourceKindInfo info)
    {
        ArgumentNullException.ThrowIfNull(name);

        foreach (var candidate in Kinds)
        {
            if (string.Equals(candidate.Name, name, StringComparison.Ordinal))
            {
                info = candidate;
                return true;
            }
        }

        info = null;
        return false;
    }

    private static ResourceKindInfo Describe(ResourceKind kind)
    {
        var name = kind.ToString();
        return new ResourceKindInfo(kind, name, ResourceTypeOf(kind), ToKebabCase(name));
    }

    private static string ResourceTypeOf(ResourceKind kind) => kind switch
    {
        ResourceKind.Organization => "Organization",
        ResourceKind.Location => "Location",
        ResourceKind.MedicationCatalogEntry or ResourceKind.CompoundMedication => "Medication",
        ResourceKind.Patient => "Patient",
        ResourceKind.HospitalEncounter or ResourceKind.EdEncounter or ResourceKind.IcuEncounter => "Encounter",
        ResourceKind.LabSpecimen or ResourceKind.MicrobiologySpecimen => "Specimen",
        ResourceKind.HospitalCondition or ResourceKind.EdCondition => "Condition",
        ResourceKind.HospitalProcedure or ResourceKind.EdProcedure or ResourceKind.IcuProcedure => "Procedure",
        ResourceKind.MedicationRequest => "MedicationRequest",
        ResourceKind.HospitalMedicationDispense or ResourceKind.EdMedicationDispense => "MedicationDispense",
        ResourceKind.EdMedicationStatement => "MedicationStatement",
        ResourceKind.HospitalMedicationAdministration or ResourceKind.IcuMedicationAdministration => "MedicationAdministration",
        ResourceKind.LabObservation
            or ResourceKind.EdObservation
            or ResourceKind.EdVitalSignsObservation
            or ResourceKind.MicrobiologyTestObservation
            or ResourceKind.MicrobiologyOrganismObservation
            or ResourceKind.MicrobiologySusceptibilityObservation
            or ResourceKind.IcuChartObservation
            or ResourceKind.IcuOutputObservation
            or ResourceKind.IcuProcedureDatetimeObservation => "Observation",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unmapped resource kind."),
    };

    private static string ToKebabCase(string pascalCase)
    {
        var builder = new StringBuilder(pascalCase.Length + 8);
        for (var i = 0; i < pascalCase.Length; i++)
        {
            var c = pascalCase[i];
            if (char.IsAsciiLetterUpper(c))
            {
                if (i > 0)
                {
                    builder.Append('-');
                }

                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
