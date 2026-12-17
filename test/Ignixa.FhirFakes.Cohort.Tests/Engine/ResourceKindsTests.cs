// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

public class ResourceKindsTests
{
    [Fact]
    public void GivenAllKinds_WhenCounted_ThenThirty() => ResourceKinds.All.Count.ShouldBe(30);

    [Fact]
    public void GivenAllKinds_WhenCastToAWritableCollection_ThenItIsReadOnly()
    {
        ResourceKinds.All.ShouldNotBeOfType<ResourceKindInfo[]>();
        ((ICollection<ResourceKindInfo>)ResourceKinds.All).IsReadOnly.ShouldBeTrue();
        Should.Throw<NotSupportedException>(() => ((IList<ResourceKindInfo>)ResourceKinds.All)[0] = ResourceKinds.All[1]);
    }

    [Fact]
    public void GivenKinds_WhenOrdered_ThenEnumOrder() => ResourceKinds.All.Select(k => (int)k.Kind).ShouldBe(Enumerable.Range(0, 30));

    [Fact]
    public void GivenFrozenValues_WhenRead_ThenUnchanged()
    {
        ((int)ResourceKind.Patient).ShouldBe(4);
        ((int)ResourceKind.IcuChartObservation).ShouldBe(27);
    }

    [Fact]
    public void GivenPathSegments_WhenCompared_ThenUnique() => ResourceKinds.All.Select(k => k.PathSegment).Distinct().Count().ShouldBe(30);

    [Fact]
    public void GivenLabObservation_WhenInfo_ThenObservationAndKebab() =>
        ResourceKinds.Get(ResourceKind.LabObservation).ShouldBe(new ResourceKindInfo(ResourceKind.LabObservation, "LabObservation", "Observation", "lab-observation"));

    [Theory]
    [InlineData(ResourceKind.Organization, ResourceKind.Location)]
    [InlineData(ResourceKind.Patient, ResourceKind.HospitalEncounter)]
    [InlineData(ResourceKind.HospitalEncounter, ResourceKind.IcuEncounter)]
    [InlineData(ResourceKind.LabSpecimen, ResourceKind.LabObservation)]
    [InlineData(ResourceKind.MedicationRequest, ResourceKind.HospitalMedicationAdministration)]
    [InlineData(ResourceKind.MicrobiologyTestObservation, ResourceKind.MicrobiologyOrganismObservation)]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation, ResourceKind.MicrobiologySusceptibilityObservation)]
    public void GivenDependentKinds_WhenOrdered_ThenDependencyFirst(ResourceKind first, ResourceKind second)
    {
        // Arrange
        var order = ResourceKinds.All.Select(k => k.Kind).ToList();

        // Act
        var firstIndex = order.IndexOf(first);
        var secondIndex = order.IndexOf(second);

        // Assert
        firstIndex.ShouldBeLessThan(secondIndex);
    }

    [Fact]
    public void GivenAllKinds_WhenResourceTypesCollected_ThenThirteenR4Types() =>
        ResourceKinds.All.Select(k => k.ResourceType).Distinct().ShouldBe(
            [
                "Patient", "Organization", "Location", "Medication", "Encounter", "Condition", "Procedure", "MedicationRequest",
                "MedicationDispense", "MedicationAdministration", "MedicationStatement", "Observation", "Specimen",
            ],
            ignoreOrder: true);

    [Theory]
    [InlineData(ResourceKind.IcuChartObservation, "icu-chart-observation")]
    [InlineData(ResourceKind.EdVitalSignsObservation, "ed-vital-signs-observation")]
    [InlineData(ResourceKind.Organization, "organization")]
    public void GivenKind_WhenInfo_ThenPathSegmentIsKebabCase(ResourceKind kind, string expected) =>
        ResourceKinds.Get(kind).PathSegment.ShouldBe(expected);

    [Theory]
    [InlineData(ResourceKind.MedicationCatalogEntry, "Medication")]
    [InlineData(ResourceKind.CompoundMedication, "Medication")]
    [InlineData(ResourceKind.MicrobiologySpecimen, "Specimen")]
    [InlineData(ResourceKind.IcuEncounter, "Encounter")]
    [InlineData(ResourceKind.EdCondition, "Condition")]
    [InlineData(ResourceKind.IcuProcedure, "Procedure")]
    [InlineData(ResourceKind.EdMedicationDispense, "MedicationDispense")]
    [InlineData(ResourceKind.EdMedicationStatement, "MedicationStatement")]
    [InlineData(ResourceKind.IcuMedicationAdministration, "MedicationAdministration")]
    [InlineData(ResourceKind.IcuProcedureDatetimeObservation, "Observation")]
    public void GivenKind_WhenInfo_ThenResourceTypeMapped(ResourceKind kind, string expected) =>
        ResourceKinds.Get(kind).ResourceType.ShouldBe(expected);

    [Theory]
    [InlineData(ResourceKind.Organization, 0, "organization", "Organization")]
    [InlineData(ResourceKind.Location, 1, "location", "Location")]
    [InlineData(ResourceKind.MedicationCatalogEntry, 2, "medication-catalog-entry", "Medication")]
    [InlineData(ResourceKind.CompoundMedication, 3, "compound-medication", "Medication")]
    [InlineData(ResourceKind.Patient, 4, "patient", "Patient")]
    [InlineData(ResourceKind.HospitalEncounter, 5, "hospital-encounter", "Encounter")]
    [InlineData(ResourceKind.EdEncounter, 6, "ed-encounter", "Encounter")]
    [InlineData(ResourceKind.IcuEncounter, 7, "icu-encounter", "Encounter")]
    [InlineData(ResourceKind.LabSpecimen, 8, "lab-specimen", "Specimen")]
    [InlineData(ResourceKind.MicrobiologySpecimen, 9, "microbiology-specimen", "Specimen")]
    [InlineData(ResourceKind.HospitalCondition, 10, "hospital-condition", "Condition")]
    [InlineData(ResourceKind.EdCondition, 11, "ed-condition", "Condition")]
    [InlineData(ResourceKind.HospitalProcedure, 12, "hospital-procedure", "Procedure")]
    [InlineData(ResourceKind.EdProcedure, 13, "ed-procedure", "Procedure")]
    [InlineData(ResourceKind.IcuProcedure, 14, "icu-procedure", "Procedure")]
    [InlineData(ResourceKind.MedicationRequest, 15, "medication-request", "MedicationRequest")]
    [InlineData(ResourceKind.HospitalMedicationDispense, 16, "hospital-medication-dispense", "MedicationDispense")]
    [InlineData(ResourceKind.EdMedicationDispense, 17, "ed-medication-dispense", "MedicationDispense")]
    [InlineData(ResourceKind.EdMedicationStatement, 18, "ed-medication-statement", "MedicationStatement")]
    [InlineData(ResourceKind.HospitalMedicationAdministration, 19, "hospital-medication-administration", "MedicationAdministration")]
    [InlineData(ResourceKind.IcuMedicationAdministration, 20, "icu-medication-administration", "MedicationAdministration")]
    [InlineData(ResourceKind.LabObservation, 21, "lab-observation", "Observation")]
    [InlineData(ResourceKind.EdObservation, 22, "ed-observation", "Observation")]
    [InlineData(ResourceKind.EdVitalSignsObservation, 23, "ed-vital-signs-observation", "Observation")]
    [InlineData(ResourceKind.MicrobiologyTestObservation, 24, "microbiology-test-observation", "Observation")]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation, 25, "microbiology-organism-observation", "Observation")]
    [InlineData(ResourceKind.MicrobiologySusceptibilityObservation, 26, "microbiology-susceptibility-observation", "Observation")]
    [InlineData(ResourceKind.IcuChartObservation, 27, "icu-chart-observation", "Observation")]
    [InlineData(ResourceKind.IcuOutputObservation, 28, "icu-output-observation", "Observation")]
    [InlineData(ResourceKind.IcuProcedureDatetimeObservation, 29, "icu-procedure-datetime-observation", "Observation")]
    public void GivenFrozenKind_WhenInfo_ThenValuePathSegmentAndResourceTypePinned(ResourceKind kind, int value, string pathSegment, string resourceType)
    {
        // Act
        var info = ResourceKinds.Get(kind);

        // Assert
        ((int)kind).ShouldBe(value);
        info.Kind.ShouldBe(kind);
        info.PathSegment.ShouldBe(pathSegment);
        info.ResourceType.ShouldBe(resourceType);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(-1)]
    public void GivenUndefinedKind_WhenGet_ThenArgumentOutOfRange(int value) =>
        Should.Throw<ArgumentOutOfRangeException>(() => ResourceKinds.Get((ResourceKind)value));

    [Fact]
    public void GivenKnownName_WhenTryGetByName_ThenFound()
    {
        // Act
        var found = ResourceKinds.TryGetByName("EdVitalSignsObservation", out var info);

        // Assert
        found.ShouldBeTrue();
        info.ShouldNotBeNull().Kind.ShouldBe(ResourceKind.EdVitalSignsObservation);
    }

    [Fact]
    public void GivenUnknownName_WhenTryGetByName_ThenFalse() => ResourceKinds.TryGetByName("nope", out _).ShouldBeFalse();
}
