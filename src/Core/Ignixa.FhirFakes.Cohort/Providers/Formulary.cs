// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// The facility formulary as one weighted pick over every <c>items.drug</c> and <c>items.compound</c> entry, resolving
/// the pick to its <see cref="FormularyEntry"/>: the facility's catalog Medication that <see cref="ReferenceProvider"/>
/// emits, the entry's inline code and its dosage. Entries are laid out in ordinal order of their kind-prefixed keys, so
/// picks never depend on the order the model wrote them; zero-weight entries (such as a drug used only as a compound
/// ingredient) are never picked.
/// </summary>
internal sealed class Formulary
{
    private const string DrugKeyPrefix = "drug:";
    private const string CompoundKeyPrefix = "compound:";

    private readonly ICategoricalDistribution _picker;
    private readonly Dictionary<string, FormularyEntry> _entries;

    private Formulary(ICategoricalDistribution picker, Dictionary<string, FormularyEntry> entries)
    {
        _picker = picker;
        _entries = entries;
    }

    /// <summary>Builds the formulary of a validated model, which has an entry with a weight above 0.</summary>
    /// <exception cref="ModelValidationException">No drug or compound has a weight above 0.</exception>
    public static Formulary Create(ItemsSection items)
    {
        var entries = new Dictionary<string, FormularyEntry>(StringComparer.Ordinal);
        var weights = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach ((string code, DrugSpec drug) in items.Drug)
        {
            entries.Add(DrugKeyPrefix + code, Entry(isCompound: false, code, new MedicationConcept(code, drug.Display, drug.System), drug.Dosing));
            weights.Add(DrugKeyPrefix + code, drug.Weight);
        }

        foreach ((string name, CompoundSpec compound) in items.Compound)
        {
            var concept = new MedicationConcept(compound.Code, compound.Display, compound.System);
            entries.Add(CompoundKeyPrefix + name, Entry(isCompound: true, compound.IngredientSetKey, concept, compound.Dosing));
            weights.Add(CompoundKeyPrefix + name, compound.Weight);
        }

        ICategoricalDistribution picker = DistributionFactory.CreateCategorical(
            new DistributionSpec(DistributionFactory.CategoricalFamily, Value: null, Knots: null, weights, Components: null), "$.items.drug");
        return new Formulary(picker, entries);
    }

    /// <summary>Picks an entry for draw <paramref name="u"/> with probability proportional to its weight.</summary>
    public FormularyEntry Pick(double u) => _entries[_picker.Pick(u)];

    private static FormularyEntry Entry(bool isCompound, string key, MedicationConcept concept, DosingSpec? dosing)
    {
        if (dosing is null)
        {
            return new FormularyEntry(isCompound, key, concept, dosage: null, dosesPerDay: null, infusion: null);
        }

        // The validated model guarantees a known frequency.
        int dosesPerDay = DosingFrequency.DosesPerDay(dosing.Frequency)!.Value;
        var dosage = new DosageTemplate(
            dosing.Dose, dosing.Unit, dosing.Route, dosing.Method, dosing.Frequency, dosesPerDay, dosing.InfusionMinutes, dosing.Rate, dosing.RateUnit);
        return new FormularyEntry(isCompound, key, concept, dosage, dosesPerDay, Infusion.Of(dosing));
    }
}
