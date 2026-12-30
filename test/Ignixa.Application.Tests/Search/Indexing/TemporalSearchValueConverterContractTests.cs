// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.Search.Indexing.Converters;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Search.Models;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.Utilities;
using Ignixa.Specification.Generated;
using NSubstitute;
using Shouldly;

namespace Ignixa.Application.Tests.Search.Indexing;

/// <summary>
/// Pins the contract the date search value converters depend on but never state: they read a temporal
/// element as <c>value.Value.ToString()</c>, and <see cref="IElement.Value"/> now hands them a
/// <see cref="FhirTemporal"/> rather than the raw wire string. That only keeps working because
/// <see cref="FhirTemporal.ToString"/> returns <see cref="FhirTemporal.Literal"/> verbatim.
/// </summary>
/// <remarks>
/// Reaching for a resolved <see cref="DateTimeOffset"/> instead would look like a type-safety improvement
/// and would silently break two things at once: partial-precision literals have no determinate instant
/// and would stop being indexed entirely, and timezone-less literals would be coerced to UTC, moving every
/// index row by the local offset. Neither shows up as an exception. This is why <see cref="FhirTemporal"/>
/// exposes no such member -- see ADR-2610.
/// </remarks>
public class TemporalSearchValueConverterContractTests
{
    private readonly R4CoreSchemaProvider _schemaProvider = new();

    [Theory]
    [InlineData("1974-12-25")]
    [InlineData("2013")]
    [InlineData("2013-04")]
    public void GivenAFhirTemporalBackedDateElement_WhenConverted_ThenItIndexesAsTheRawWireStringDid(string literal)
    {
        // Arrange
        var birthDate = ParseSingle($$"""{"resourceType":"Patient","id":"p1","birthDate":"{{literal}}"}""", "birthDate");
        birthDate.Value.ShouldBeOfType<FhirTemporal>();

        // Act
        var converted = new DateToDateTimeSearchValueConverter().ConvertTo(birthDate).ToList();

        // Assert
        var actual = converted.ShouldHaveSingleItem().ShouldBeOfType<DateTimeSearchValue>();
        var expected = new DateTimeSearchValue(PartialDateTime.Parse(literal));
        actual.Start.ShouldBe(expected.Start);
        actual.End.ShouldBe(expected.End);
    }

    [Theory]
    [InlineData("2013-04-02T09:30:10+01:00")]
    [InlineData("2013-04-02T09:30:10Z")]
    [InlineData("2013-04-02T09:30:10")]
    [InlineData("2013")]
    public void GivenAFhirTemporalBackedDateTimeElement_WhenConverted_ThenItIndexesAsTheRawWireStringDid(string literal)
    {
        // The timezone-less case is the one with teeth: resolving it to an instant has to assume a zone,
        // so a converter reading anything but the literal would move the indexed row by the local offset
        // and no test that only covers offset-bearing literals would notice.

        // Arrange
        var effective = ParseSingle(
            $$"""{"resourceType":"Observation","id":"o1","status":"final","effectiveDateTime":"{{literal}}"}""",
            "effectiveDateTime");
        effective.Value.ShouldBeOfType<FhirTemporal>();

        // Act
        var converted = new DateToDateTimeSearchValueConverter().ConvertTo(effective).ToList();

        // Assert
        var actual = converted.ShouldHaveSingleItem().ShouldBeOfType<DateTimeSearchValue>();
        var expected = new DateTimeSearchValue(PartialDateTime.Parse(literal));
        actual.Start.ShouldBe(expected.Start);
        actual.End.ShouldBe(expected.End);
    }

    [Theory]
    [InlineData("2015-02-07T13:28:17.239+02:00")]
    [InlineData("2015-02-07T13:28:17Z")]
    public void GivenAFhirTemporalBackedInstantElement_WhenConverted_ThenItIndexesAsTheRawWireStringDid(string literal)
    {
        // The baseline here is deliberately not PartialDateTime.Parse alone. InstantToDateTimeSearchValueConverter
        // narrows to a single DateTimeOffset instead, which produces a point rather than a range, so a
        // second-precision instant and a second-precision dateTime index differently even when they carry
        // the identical literal. That is required, not incidental: the date search parameter section of the
        // spec (https://hl7.org/fhir/R4/search.html#date) gives dateTime "the range of the value as defined
        // above" but gives instant "an interval with an effective width of 0". Aligning the two converters
        // would therefore break whichever one was moved. DateSearchIndexingSemanticsTests asserts the two
        // shapes directly and cites the text; this test only pins the instant converter against its own
        // raw-string behaviour, so that the FhirTemporal-backed IElement.Value keeps feeding it what the
        // wire string used to.

        // Arrange
        var recorded = ParseSingle(
            $$"""{"resourceType":"Provenance","id":"pr1","recorded":"{{literal}}"}""",
            "recorded");
        recorded.Value.ShouldBeOfType<FhirTemporal>();

        // Act
        var converted = new InstantToDateTimeSearchValueConverter().ConvertTo(recorded).ToList();

        // Assert
        var actual = converted.ShouldHaveSingleItem().ShouldBeOfType<DateTimeSearchValue>();
        var expected = new DateTimeSearchValue(PrimitiveTypeConverter.ConvertTo<DateTimeOffset>(literal));
        actual.Start.ShouldBe(expected.Start);
        actual.End.ShouldBe(expected.End);
    }

    [Theory]
    [InlineData("2013-04-02T09:30:10+01:00", "2013-04-03T09:30:10+01:00")]
    [InlineData("2013-04-02T09:30:10", "2013-04-03T09:30:10")]
    [InlineData("2013", "2014")]
    public void GivenAFhirTemporalBackedPeriod_WhenConverted_ThenItIndexesAsTheRawWireStringsDid(
        string start,
        string end)
    {
        // Period reaches its bounds through IElement.Scalar, which also yields FhirTemporal now, so it
        // depends on the same ToString() contract one level down.

        // Arrange
        var period = ParseSingle(
            $$"""{"resourceType":"Encounter","period":{"start":"{{start}}","end":"{{end}}"},"status":"finished","id":"e1"}""",
            "period");

        // Act
        var converted = new PeriodToDateTimeSearchValueConverter().ConvertTo(period).ToList();

        // Assert
        var actual = converted.ShouldHaveSingleItem().ShouldBeOfType<DateTimeSearchValue>();
        var expected = new DateTimeSearchValue(PartialDateTime.Parse(start), PartialDateTime.Parse(end));
        actual.Start.ShouldBe(expected.Start);
        actual.End.ShouldBe(expected.End);
    }

    [Fact]
    public void GivenAFhirTemporalBackedElement_WhenStringified_ThenItReproducesTheWireLiteralExactly()
    {
        // The single assumption every converter above rests on, stated once and directly.

        // Arrange
        const string Literal = "2013-04-02T09:30:10+01:00";
        var effective = ParseSingle(
            $$"""{"resourceType":"Observation","id":"o1","status":"final","effectiveDateTime":"{{Literal}}"}""",
            "effectiveDateTime");

        // Assert
        effective.Value.ShouldBeOfType<FhirTemporal>();
        effective.Value!.ToString().ShouldBe(Literal);
    }

    [Fact]
    public void GivenANineDigitInstant_WhenConverted_ThenItIsTruncatedToAPointInTheSameYear()
    {
        // Arrange
        var recorded = ParseSingle(
            """{"resourceType":"Provenance","id":"pr1","recorded":"2016-12-31T23:59:59.999999999Z"}""",
            "recorded");

        // Act
        var converted = new InstantToDateTimeSearchValueConverter().ConvertTo(recorded).ToList();

        // Assert
        var actual = converted.ShouldHaveSingleItem().ShouldBeOfType<DateTimeSearchValue>();
        var expected = new DateTimeOffset(2016, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(9_999_999);
        actual.Start.ShouldBe(expected);
        actual.End.ShouldBe(expected);
    }

    public static TheoryData<object> ClrInstants =>
    [
        new DateTimeOffset(2015, 2, 7, 15, 28, 17, TimeSpan.FromHours(2)),
        new DateTime(2015, 2, 7, 13, 28, 17, DateTimeKind.Utc),
    ];

    [Theory]
    [MemberData(nameof(ClrInstants))]
    public void GivenAnInstantHeldAsAClrTemporal_WhenConverted_ThenItIndexesAsThatPoint(object value)
    {
        var actual = new InstantToDateTimeSearchValueConverter().ConvertTo(InstantHolding(value))
            .ShouldHaveSingleItem().ShouldBeOfType<DateTimeSearchValue>();

        var expected = new DateTimeOffset(2015, 2, 7, 13, 28, 17, TimeSpan.Zero);
        actual.Start.ShouldBe(expected);
        actual.End.ShouldBe(expected);
    }

    [Fact]
    public void GivenAnInstantHeldAsAClrDateTimeWithoutAZone_WhenConverted_ThenItThrows()
    {
        var recorded = InstantHolding(new DateTime(2015, 2, 7, 13, 28, 17, DateTimeKind.Unspecified));

        Should.Throw<FormatException>(() => new InstantToDateTimeSearchValueConverter().ConvertTo(recorded));
    }

    [Theory]
    [InlineData("2016-12-31T23:59:60Z")]
    [InlineData("2015-02-07T13:28:17+0200")]
    [InlineData("2015-02-07T13:28:17")]
    [InlineData("2015-02-07T13:28Z")]
    [InlineData("2015")]
    [InlineData("not-an-instant")]
    public void GivenAValueThatIsNotAnInstant_WhenConverted_ThenItThrowsRatherThanIndexingAnotherInstant(string literal)
    {
        var recorded = ParseSingle($$"""{"resourceType":"Provenance","id":"pr1","recorded":"{{literal}}"}""", "recorded");

        Should.Throw<FormatException>(() => new InstantToDateTimeSearchValueConverter().ConvertTo(recorded));
    }

    private IElement ParseSingle(string json, string path)
    {
        var resource = JsonSourceNodeFactory.Parse(json).ToElement(_schemaProvider);

        return resource.Select(path).ShouldHaveSingleItem();
    }

    private static IElement InstantHolding(object value)
    {
        var element = Substitute.For<IElement>();
        element.InstanceType.Returns("instant");
        element.Value.Returns(value);
        return element;
    }
}
