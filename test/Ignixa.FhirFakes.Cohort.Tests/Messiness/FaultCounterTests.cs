// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

public class FaultCounterTests
{
    [Fact]
    public void GivenNoRecords_WhenCounted_ThenEmpty() => new FaultCounter().Counts.ShouldBeEmpty();

    [Fact]
    public void GivenRecords_WhenCounted_ThenCountsByFaultNameInOrdinalOrder()
    {
        // Arrange
        var counter = new FaultCounter();

        // Act
        counter.Record(ResourceKind.LabObservation, "a", FaultKind.UnitVariant);
        counter.Record(ResourceKind.IcuChartObservation, "b", FaultKind.UnitVariant);
        counter.Record(ResourceKind.LabObservation, "a", FaultKind.MissingUnit);
        counter.Record(ResourceKind.HospitalEncounter, "c", FaultKind.DroppedOptionalLink);

        // Assert
        counter.Counts.ShouldBe(
            [
                new KeyValuePair<string, long>("DroppedOptionalLink", 1),
                new KeyValuePair<string, long>("MissingUnit", 1),
                new KeyValuePair<string, long>("UnitVariant", 2),
            ]);
    }

    [Fact]
    public void GivenCountsTaken_WhenMoreRecorded_ThenEarlierSnapshotUnchangedAndReadOnly()
    {
        // Arrange
        var counter = new FaultCounter();
        counter.Record(ResourceKind.LabObservation, "a", FaultKind.UnitVariant);
        IReadOnlyDictionary<string, long> snapshot = counter.Counts;

        // Act
        counter.Record(ResourceKind.LabObservation, "b", FaultKind.UnitVariant);

        // Assert
        snapshot["UnitVariant"].ShouldBe(1);
        counter.Counts["UnitVariant"].ShouldBe(2);
        Should.Throw<NotSupportedException>(() => ((IDictionary<string, long>)snapshot).Add("MissingUnit", 1));
    }

    [Fact]
    public void GivenUndefinedFault_WhenRecorded_ThenThrows() =>
        Should.Throw<ArgumentOutOfRangeException>(() => new FaultCounter().Record(ResourceKind.LabObservation, "a", (FaultKind)99));

    [Fact]
    public void GivenNullResourceId_WhenRecorded_ThenThrows() =>
        Should.Throw<ArgumentNullException>(() => new FaultCounter().Record(ResourceKind.LabObservation, null!, FaultKind.UnitVariant));
}
