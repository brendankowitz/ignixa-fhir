// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

/// <summary>
/// Business identifiers are unique by construction: within every kind's fixed shape, distinct (prefix, kind, fields,
/// tail) tuples format to distinct strings, also across kinds that share an identifier system.
/// </summary>
public class BusinessIdentifiersTests
{
    private static readonly long[] Prefixes = [0, 1, 10, 11, 123_456_789];
    private static readonly int[] Values = [0, 1, 9, 10, 11, 100, int.MaxValue];
    private static readonly string?[] Tails = [null, string.Empty, "-", "1", "1-2", "8867-4", "a-b-c", "µ\"x\""];

    [Fact]
    public void GivenEveryFormattedKind_WhenDistinctTuplesFormatted_ThenEveryStringIsDistinct()
    {
        // Arrange
        HashSet<string> formatted = new(StringComparer.Ordinal);
        long tuples = 0;

        // Act
        foreach (ResourceKind kind in Enum.GetValues<ResourceKind>().Where(BusinessIdentifiers.IsFormatted))
        {
            (int arity, bool tail) = BusinessIdentifiers.ShapeOf(kind);
            foreach (long prefix in Prefixes)
            {
                foreach (int[] fields in Tuples(arity))
                {
                    foreach (string? suffix in tail ? Tails : [null])
                    {
                        formatted.Add(BusinessIdentifiers.Format(prefix, kind, fields, suffix));
                        tuples++;
                    }
                }
            }
        }

        // Assert
        tuples.ShouldBeGreaterThan(25_000);
        formatted.Count.ShouldBe((int)tuples);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(1UL)]
    [InlineData(42UL)]
    [InlineData(ulong.MaxValue)]
    public void GivenAnySeed_WhenRecordNumbersDrawn_ThenNoneHasFewerThanNineDigits(ulong seed)
    {
        // Act
        long first = BusinessIdentifiers.MedicalRecordNumber(seed, 0);
        long later = BusinessIdentifiers.MedicalRecordNumber(seed, 1_000_000_000);

        // Assert: the base starts at 10^8, so no record number can share the 8-digit space of real-world record ids.
        first.ShouldBeInRange(100_000_000, 499_999_999);
        later.ShouldBe(first + 1_000_000_000);
    }

    [Fact]
    public void GivenTuple_WhenFormatted_ThenPinnedSourceStyleKey()
    {
        // Act / Assert
        BusinessIdentifiers.Format(123_456_789, ResourceKind.IcuChartObservation, [0, 15], "8867-4").ShouldBe("123456789-27-0-15-8867-4");
        BusinessIdentifiers.Format(123_456_789, ResourceKind.HospitalEncounter, [2], null).ShouldBe("123456789-05-2");
        BusinessIdentifiers.Format(123_456_789, ResourceKind.MicrobiologySusceptibilityObservation, [0, 1, 2, 3], null).ShouldBe("123456789-26-0-1-2-3");
        BusinessIdentifiers.Format(3, ResourceKind.Location, [], null).ShouldBe("3-01");
        BusinessIdentifiers.Format(3, ResourceKind.Location, [], "micu").ShouldBe("3-01-micu");
    }

    [Theory]
    [InlineData(ResourceKind.HospitalEncounter, 0)]
    [InlineData(ResourceKind.HospitalEncounter, 2)]
    [InlineData(ResourceKind.MicrobiologySusceptibilityObservation, 3)]
    [InlineData(ResourceKind.Location, 1)]
    public void GivenWrongArity_WhenFormatted_ThenThrows(ResourceKind kind, int arity) =>
        Should.Throw<ArgumentException>(() => BusinessIdentifiers.Format(1, kind, new int[arity], null));

    [Fact]
    public void GivenTailOnKindWithoutTail_WhenFormatted_ThenThrows() =>
        Should.Throw<ArgumentException>(() => BusinessIdentifiers.Format(1, ResourceKind.HospitalEncounter, [0], "x"));

    [Theory]
    [InlineData(ResourceKind.Organization)]
    [InlineData(ResourceKind.Patient)]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.IcuProcedure)]
    public void GivenKindNotFormattedHere_WhenFormatted_ThenThrows(ResourceKind kind)
    {
        // Act / Assert: these kinds use the facility index, the record number or their encounter's identifier instead.
        BusinessIdentifiers.IsFormatted(kind).ShouldBeFalse();
        Should.Throw<ArgumentException>(() => BusinessIdentifiers.Format(1, kind, [0], null));
    }

    [Fact]
    public void GivenNegativeFieldOrPrefix_WhenFormatted_ThenThrows()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => BusinessIdentifiers.Format(1, ResourceKind.HospitalEncounter, [-1], null));
        Should.Throw<ArgumentOutOfRangeException>(() => BusinessIdentifiers.Format(-1, ResourceKind.HospitalEncounter, [0], null));
    }

    [Fact]
    public void GivenLongTail_WhenFormatted_ThenWrittenWhole()
    {
        // Arrange
        string tail = new('x', 600);

        // Act / Assert
        BusinessIdentifiers.Format(1, ResourceKind.LabObservation, [0, 0], tail).ShouldBe("1-21-0-0-" + tail);
    }

    private static IEnumerable<int[]> Tuples(int arity)
    {
        if (arity == 0)
        {
            yield return [];
            yield break;
        }

        foreach (int[] rest in Tuples(arity - 1))
        {
            foreach (int value in Values)
            {
                yield return [.. rest, value];
            }
        }
    }
}
