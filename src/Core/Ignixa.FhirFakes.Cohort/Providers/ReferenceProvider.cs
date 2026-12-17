// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Globalization;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// Emits one facility's reference resources: its Organization, a building Location, one Location per
/// <c>topology.units</c> entry (within the building), one catalog Medication per <c>items.drug</c> entry and one
/// compound Medication per <c>items.compound</c> entry (referencing its ingredients' catalog Medications), in that order,
/// each map in key order. Nothing is random:
/// the output is a pure function of the model, the seed and the facility index.
/// </summary>
/// <remarks>
/// Every id is facility-scoped (<see cref="DeterministicIds.DeriveReference"/>) and computable from the seed, the
/// facility and a model key alone, so patient-scoped providers reference these resources without lookups and every
/// reference stays within the facility. The medication catalog is therefore repeated per facility, a per-facility
/// formulary: each shard owning a facility emits the catalog it references, with no cross-shard coordination.
/// The Organization's identifier value is the facility index; every other resource's is the facility index, the kind
/// and its catalog key (<see cref="BusinessIdentifiers.Format"/>): none for the building, the unit key, the drug code or
/// the ingredient set, so each is unique within the facility by construction.
/// Immutable after construction, so one instance is thread-safe.
/// </remarks>
internal sealed class ReferenceProvider
{
    private const string OrganizationLocalKey = "org";
    private const string SiteLocalKey = "site";
    private const string UnitLocalKeyPrefix = "unit:";
    private const string MedicationLocalKeyPrefix = "med:";
    private const string CompoundLocalKeyPrefix = "compound:";

    private readonly OrganizationEmitter _organizations;
    private readonly LocationEmitter _locations;
    private readonly MedicationEmitter _medications;
    private readonly Unit[] _units;
    private readonly KeyValuePair<string, DrugSpec>[] _drugs;
    private readonly Compound[] _compounds;

    public ReferenceProvider(OrganizationEmitter organizations, LocationEmitter locations, MedicationEmitter medications, CohortModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _organizations = organizations;
        _locations = locations;
        _medications = medications;

        // The validated model guarantees every role, physical type and ingredient below resolves.
        _units =
        [
            .. model.Topology.Units.Select(unit => new Unit(
                unit.Key,
                unit.Value.Name,
                LocationTerminology.RoleType(unit.Value.Role)!.Value,
                unit.Value.PhysicalType,
                LocationTerminology.UnitPhysicalTypeDisplay(unit.Value.PhysicalType)!)),
        ];
        _drugs = [.. model.Items.Drug];
        _compounds = [.. model.Items.Compound.Values.Select(compound => new Compound(compound.IngredientSetKey, compound.Display, [.. compound.Ingredients]))];
    }

    /// <summary>The id of facility <paramref name="facility"/>'s Organization, which its patients' <c>managingOrganization</c> references.</summary>
    public static string OrganizationId(ulong seed, long facility) =>
        DeterministicIds.DeriveReference(seed, ResourceKind.Organization, facility, OrganizationLocalKey);

    /// <summary>The id of facility <paramref name="facility"/>'s building Location, which contains its units.</summary>
    public static string SiteLocationId(ulong seed, long facility) =>
        DeterministicIds.DeriveReference(seed, ResourceKind.Location, facility, SiteLocalKey);

    /// <summary>The id of the Location of unit <paramref name="unitKey"/> (a <c>topology.units</c> key) in facility <paramref name="facility"/>.</summary>
    public static string LocationId(ulong seed, long facility, string unitKey) =>
        DeterministicIds.DeriveReference(seed, ResourceKind.Location, facility, UnitLocalKeyPrefix + unitKey);

    /// <summary>The id of facility <paramref name="facility"/>'s catalog Medication for drug <paramref name="code"/> (an <c>items.drug</c> key).</summary>
    public static string MedicationId(ulong seed, long facility, string code) =>
        DeterministicIds.DeriveReference(seed, ResourceKind.MedicationCatalogEntry, facility, MedicationLocalKeyPrefix + code);

    /// <summary>
    /// The id of facility <paramref name="facility"/>'s compound Medication with <paramref name="ingredients"/> (codes of
    /// <c>items.drug</c>), in any order.
    /// </summary>
    public static string CompoundMedicationId(ulong seed, long facility, IEnumerable<string> ingredients) =>
        CompoundMedicationIdBySetKey(seed, facility, CompoundSpec.SetKey(ingredients));

    /// <summary>
    /// The id of facility <paramref name="facility"/>'s compound Medication whose <see cref="CompoundSpec.IngredientSetKey"/> is
    /// <paramref name="ingredientSetKey"/>, for callers that already hold the key.
    /// </summary>
    public static string CompoundMedicationIdBySetKey(ulong seed, long facility, string ingredientSetKey) =>
        DeterministicIds.DeriveReference(seed, ResourceKind.CompoundMedication, facility, CompoundLocalKeyPrefix + ingredientSetKey);

    /// <summary>
    /// Emits facility <paramref name="facility"/>'s reference resources through <paramref name="buffer"/>, which must be
    /// empty and is left empty, into <paramref name="writer"/>.
    /// </summary>
    public void Generate(ulong seed, long facility, ArrayBufferWriter<byte> buffer, IResourceWriter writer)
    {
        string organizationId = OrganizationId(seed, facility);
        string name = string.Create(CultureInfo.InvariantCulture, $"Hospital {facility}");
        var organization = new OrganizationValues(organizationId, facility.ToString(CultureInfo.InvariantCulture), name);
        _organizations.Write(in organization, buffer);
        Commit(ResourceKind.Organization, buffer, writer);

        string siteId = SiteLocationId(seed, facility);
        var site = new LocationValues(
            siteId,
            BusinessIdentifiers.Format(facility, ResourceKind.Location, [], null),
            $"{name} main building",
            null,
            null,
            LocationTerminology.BuildingCode,
            LocationTerminology.BuildingDisplay,
            organizationId,
            null);
        _locations.Write(in site, buffer);
        Commit(ResourceKind.Location, buffer, writer);

        foreach (Unit unit in _units)
        {
            var location = new LocationValues(
                LocationId(seed, facility, unit.Key),
                BusinessIdentifiers.Format(facility, ResourceKind.Location, [], unit.Key),
                unit.Name,
                unit.Type.Code,
                unit.Type.Display,
                unit.PhysicalTypeCode,
                unit.PhysicalTypeDisplay,
                organizationId,
                siteId);
            _locations.Write(in location, buffer);
            Commit(ResourceKind.Location, buffer, writer);
        }

        foreach ((string code, DrugSpec drug) in _drugs)
        {
            var medication = new MedicationValues(
                MedicationId(seed, facility, code),
                BusinessIdentifiers.Format(facility, ResourceKind.MedicationCatalogEntry, [], code),
                code,
                drug.System);
            _medications.WriteCatalogEntry(in medication, buffer);
            Commit(ResourceKind.MedicationCatalogEntry, buffer, writer);
        }

        foreach (Compound compound in _compounds)
        {
            var medication = new CompoundMedicationValues(
                CompoundMedicationIdBySetKey(seed, facility, compound.IngredientSetKey),
                BusinessIdentifiers.Format(facility, ResourceKind.CompoundMedication, [], compound.IngredientSetKey),
                compound.Display,
                [.. compound.Ingredients.Select(code => MedicationId(seed, facility, code))]);
            _medications.WriteCompound(in medication, buffer);
            Commit(ResourceKind.CompoundMedication, buffer, writer);
        }
    }

    private static void Commit(ResourceKind kind, ArrayBufferWriter<byte> buffer, IResourceWriter writer)
    {
        writer.Write(kind, buffer.WrittenSpan);
        buffer.ResetWrittenCount();
    }

    private sealed record Unit(string Key, string Name, (string Code, string Display) Type, string PhysicalTypeCode, string PhysicalTypeDisplay);

    private sealed record Compound(string IngredientSetKey, string Display, string[] Ingredients);
}
