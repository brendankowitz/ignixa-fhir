// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns <c>chains.&lt;name&gt;{share, children}</c> for every name of <see cref="ChainNames.All"/> from the
/// references children hold to their parents: a hospital dispense's <c>authorizingPrescription</c> and a hospital
/// administration's <c>request</c> name a medication order; an organism's and a susceptibility's <c>derivedFrom</c> name
/// the culture or the organism. <c>share</c> is the share of parents with at least one child; <c>children</c> the
/// distribution of a parent's children given at least one (so every knot is at least 1), and for administrations the doses
/// planned, which the discharge may have cut. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>The share is one cell resting on the parents' distinct patients (suppressed as
/// <see cref="SectionCells.Share"/> says), and <c>children</c> one resting on the patients of parents with a child. A
/// chain without parents is not learned. A child naming a parent the corpus lacks counts in
/// <c>support.chains.orphanChildren</c>, one naming no parent in <c>unlinkedChildren</c>; a child naming one parent
/// twice counts once. <c>support.chains.cells</c> (<see cref="CellSupport"/>) gives a written share its parents as
/// records and a written <c>children</c> table its parents with a child.</para>
/// <para><c>requestToAdministration.children</c> is what the engine plans before the discharge cuts it, so it is estimated from
/// the orders <see cref="DoseCuts"/> can tell cut from whole (<see cref="CutValues"/>). When those rest on too few patients, and
/// when the analyzer is given none, as for a verifier, which compares doses given, it is the table of the doses given.
/// <c>support.chains.administrations</c> says which: <c>planned</c> or <c>given</c>.</para>
/// <para><c>testToOrganism.share</c> is learned over every culture. A per-test <c>items.microTest.*.positivity</c>
/// overrides it; the items section learns that (<see cref="CatalogAnalyzer"/>), so merged over any model the learned
/// positivity applies to every test it covers and this share only to the others.</para>
/// <para>Memory: per parent, a 64-bit id hash and patient key (about 24 to 40 bytes with dictionary overhead); per
/// distinct parent named by a child, a hash and a count. A repeated parent counts once; a repeated child counts again.
/// Every result depends only on the multiset of records.</para>
/// </remarks>
internal sealed class ChainAnalyzer(DoseCuts? cuts = null) : IModelSectionAnalyzer
{
    private const int CountDecimals = 2;
    private const string PlannedDoses = "planned";
    private const string GivenDoses = "given";
    private const ulong ParentSeed = 0x7061_7265_6E74_7321; // "parents!"

    private const string Note =
        "testToOrganism.share is learned over every culture; items.microTest.*.positivity overrides it per test and is learned in the items section. "
        + "administrations says whether requestToAdministration.children counts the doses planned, estimated from the orders whose "
        + "time, frequency and discharge are known, or the doses given, which the engine then cuts at the discharge again.";

    // In ChainNames.All order.
    private static readonly Chain[] Chains =
    [
        new(ChainNames.OrganismToSusceptibility, ResourceKind.MicrobiologyOrganismObservation, ResourceKind.MicrobiologySusceptibilityObservation, "derivedFrom", "Observation"),
        new(ChainNames.RequestToAdministration, ResourceKind.MedicationRequest, ResourceKind.HospitalMedicationAdministration, "request", "MedicationRequest"),
        new(ChainNames.RequestToDispense, ResourceKind.MedicationRequest, ResourceKind.HospitalMedicationDispense, "authorizingPrescription", "MedicationRequest"),
        new(ChainNames.TestToOrganism, ResourceKind.MicrobiologyTestObservation, ResourceKind.MicrobiologyOrganismObservation, "derivedFrom", "Observation"),
    ];

    private readonly SectionSupport _support = new();
    private readonly ChainTally[] _tallies = [.. Chains.Select(_ => new ChainTally())];
    private long _unlinkedChildren;

    public string Section => "chains";

    /// <summary>The kinds of the parents and the children of chain <paramref name="name"/> (<see cref="ChainNames"/>).</summary>
    public static (ResourceKind Parent, ResourceKind Child) KindsOf(string name)
    {
        Chain chain = Chains.Single(chain => chain.Name == name);
        return (chain.Parent, chain.Child);
    }

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        if (kind is ResourceKind.MedicationCatalogEntry or ResourceKind.CompoundMedication)
        {
            cuts?.ObserveMedication(resource);
            return;
        }

        bool counted = false;
        for (int i = 0; i < Chains.Length; i++)
        {
            Chain chain = Chains[i];
            if (kind == chain.Parent)
            {
                ulong parent = ObserveParent(_tallies[i], resource);
                if (chain.Name == ChainNames.RequestToAdministration)
                {
                    cuts?.ObserveOrder(parent, resource);
                }
            }
            else if (kind == chain.Child)
            {
                ObserveChild(chain, _tallies[i], resource);
            }
            else
            {
                continue;
            }

            if (!counted)
            {
                _support.Count(resource);
                counted = true;
            }
        }
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        var section = new JsonObject();
        var cellSupport = new CellSupport();
        long suppressedCells = 0;
        long orphanChildren = 0;
        string administrations = GivenDoses;
        for (int i = 0; i < Chains.Length; i++)
        {
            ChainTally tally = _tallies[i];
            long parentsWithChildren = 0;
            var cells = new SectionCells(options);
            QuantileSketch children = cells.NewSketch();
            var patients = new HashSet<ulong>();
            var patientsWithHit = new HashSet<ulong>();
            var patientsWithMiss = new HashSet<ulong>();
            foreach ((ulong parent, ulong patient) in tally.Parents)
            {
                int count = tally.Children.GetValueOrDefault(parent);
                parentsWithChildren += count > 0 ? 1 : 0;
                if (count > 0 && patient != 0)
                {
                    children.Add(count, patient);
                }
                else if (count > 0)
                {
                    // A parent without a patient adds its count but no patient to any knot window.
                    children.Add(count);
                }

                if (patient != 0)
                {
                    patients.Add(patient);
                    (count > 0 ? patientsWithHit : patientsWithMiss).Add(patient);
                }
            }

            foreach ((ulong parent, int count) in tally.Children)
            {
                orphanChildren += tally.Parents.ContainsKey(parent) ? 0 : count;
            }

            string name = Chains[i].Name;
            if (cells.Share("share", parentsWithChildren, tally.Parents.Count, patients.Count, patientsWithHit.Count, patientsWithMiss.Count))
            {
                cellSupport.Add(CellSupport.PathOf(Section, name, "share"), patients.Count, tally.Parents.Count);
            }

            int childrenPatients = patientsWithHit.Count;
            long childrenParents = parentsWithChildren;
            if (name == ChainNames.RequestToAdministration && Planned(cells, tally) is { } planned)
            {
                (children, childrenPatients, childrenParents) = planned;
                administrations = PlannedDoses;
            }

            if (cells.Quantiles("children", children, childrenPatients, CountDecimals, least: 1))
            {
                cellSupport.Add(CellSupport.PathOf(Section, name, "children"), childrenPatients, childrenParents);
            }

            suppressedCells += cells.SuppressedCells;
            if (cells.Section.Count > 0)
            {
                section[Chains[i].Name] = cells.Section;
            }
        }

        if (section.Count > 0)
        {
            modelOut[Section] = section;
        }

        _support.Write(modelOut, Section, suppressedCells);
        cellSupport.Write(modelOut, Section);
        JsonNode support = modelOut[SectionSupport.SupportProperty]![Section]!;
        support["orphanChildren"] = orphanChildren;
        support["unlinkedChildren"] = _unlinkedChildren;
        support["administrations"] = administrations;
        support["note"] = Note;
    }

    // The doses planned per administered order, their patients and orders, from the orders that can be told cut from whole;
    // null when those rest on too few patients.
    private (QuantileSketch Values, int Patients, long Orders)? Planned(SectionCells cells, ChainTally orders)
    {
        if (cuts is null)
        {
            return null;
        }

        var doses = new CutValues();
        foreach ((ulong order, ulong patient) in orders.Parents)
        {
            if (orders.Children.TryGetValue(order, out int given) && cuts.IsCut(order, given) is { } isCut)
            {
                doses.Add(given, isCut, patient == 0 ? null : patient);
            }
        }

        (QuantileSketch values, int patients) = doses.Uncut(cells);
        return cells.IsThin(patients) || patients == 0 ? null : (values, patients, doses.Count);
    }

    private static ulong ParentKey(string id) => StableHash.Hash64(id, ParentSeed);

    private static ulong ObserveParent(ChainTally tally, JsonElement resource)
    {
        if (FhirReference.StringProperty(resource, "id") is not { Length: > 0 } id)
        {
            throw new InvalidDataException("A chain parent has no id.");
        }

        ulong patient = PatientKeys.TryGet(resource, out ulong key) ? key : 0;
        ulong parent = ParentKey(id);
        tally.Parents[parent] = tally.Parents.TryGetValue(parent, out ulong existing) ? Math.Min(existing, patient) : patient;
        return parent;
    }

    private void ObserveChild(Chain chain, ChainTally tally, JsonElement resource)
    {
        // The property is one Reference or an array of them; a child naming one parent twice counts once.
        List<ulong> parents = [];
        if (resource.TryGetProperty(chain.Property, out JsonElement value))
        {
            IEnumerable<JsonElement> references = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [value];
            foreach (JsonElement reference in references)
            {
                if (reference.ValueKind == JsonValueKind.Object
                    && FhirReference.IdOf(FhirReference.StringProperty(reference, "reference"), chain.ParentType) is { Length: > 0 } id
                    && !parents.Contains(ParentKey(id)))
                {
                    parents.Add(ParentKey(id));
                }
            }
        }

        if (parents.Count == 0)
        {
            _unlinkedChildren++;
            return;
        }

        foreach (ulong parent in parents)
        {
            tally.Children[parent] = tally.Children.GetValueOrDefault(parent) + 1;
        }
    }

    private sealed record Chain(string Name, ResourceKind Parent, ResourceKind Child, string Property, string ParentType);

    private sealed class ChainTally
    {
        public Dictionary<ulong, ulong> Parents { get; } = [];

        public Dictionary<ulong, int> Children { get; } = [];
    }
}
