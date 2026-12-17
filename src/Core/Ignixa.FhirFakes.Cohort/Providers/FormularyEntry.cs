// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// One <c>items.drug</c> or <c>items.compound</c> entry as the medication kinds write it: the facility catalog Medication an
/// order references, the concept a resource codes inline, and the dosage, if the entry has one. Immutable, so thread-safe.
/// </summary>
internal sealed class FormularyEntry(bool isCompound, string key, MedicationConcept concept, DosageTemplate? dosage)
{
    /// <summary>The entry coded inline: a drug by its code, a compound by its own code or, without one, its display.</summary>
    public MedicationConcept Concept { get; } = concept;

    /// <summary>How the entry is given, or null for an entry without dosing.</summary>
    public DosageTemplate? Dosage { get; } = dosage;

    /// <summary>The id of facility <paramref name="facility"/>'s Medication for the entry, which <see cref="ReferenceProvider"/> emits.</summary>
    public string MedicationId(ulong seed, long facility) => isCompound
        ? ReferenceProvider.CompoundMedicationIdBySetKey(seed, facility, key)
        : ReferenceProvider.MedicationId(seed, facility, key);
}
