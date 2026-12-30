// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Evaluation.Functions;
using Ignixa.FhirPath.Parser;
using Ignixa.FhirPath.Types;
using Shouldly;

namespace Ignixa.FhirPath.Tests.Evaluation;

/// <summary>
/// The input failures that still answer empty / "not compatible" after the catch-alls behind them were
/// narrowed to the exceptions they mean (#538). Each row is a failure the narrowed handler must still catch.
/// </summary>
public class NarrowedFailureHandlingTests
{
    private readonly FhirPathParser _parser = new();
    private readonly FhirPathEvaluator _evaluator = new();

    [Theory]
    [InlineData("'not*base64'.decode('base64')")]
    [InlineData("'abc'.decode('urlbase64')")]
    [InlineData("'zz'.decode('hex')")]
    [InlineData("'abc'.decode('hex')")]
    public void GivenTextThatIsNotInTheEncoding_WhenDecoding_ThenTheResultIsEmpty(string expression)
    {
        // Act & Assert
        Evaluate(expression).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'100%'.unescape('url')", "100%")]
    [InlineData("'%E0%A4%A'.unescape('url')", "%E0%A4%A")]
    [InlineData("'&bogus; &amp'.unescape('html')", "&bogus; &amp")]
    [InlineData(@"'\\u12'.unescape('json')", @"\u12")]
    public void GivenAMalformedEscape_WhenUnescaping_ThenItIsLeftInPlace(string expression, string expected)
    {
        // Act
        var result = Evaluate(expression).Single().Value;

        // Assert
        result.ShouldBe(expected);
    }

    [Theory]
    [InlineData("'2023-02-30'.toDate()", false)]
    [InlineData("'2023-02-29'.toDate()", false)]
    [InlineData("'0000-01-01'.toDate()", false)]
    [InlineData("'2024-02-29'.toDate()", true)]
    [InlineData("'0000-01'.toDate()", true)]
    public void GivenADateString_WhenConvertingToDate_ThenOnlyARealCalendarDayConverts(string expression, bool converts)
    {
        // Act & Assert
        Evaluate(expression).Any().ShouldBe(converts);
    }

    [Theory]
    [InlineData("@0000-01-01.duration(@2020-01-01)")]
    [InlineData("@2020-01-01.difference(@0000-01-01)")]
    public void GivenADateDotNetCannotRepresent_WhenMeasuringBetweenDates_ThenTheResultIsEmpty(string expression)
    {
        // Act & Assert
        Evaluate(expression).ShouldBeEmpty();
    }

    /// <summary>
    /// One row per exception type Fhir.Metrics raises for a unit it cannot handle; removing any type from the
    /// converter's filter fails its row.
    /// </summary>
    [Theory]
    [InlineData("xyz")] // ArgumentException: unknown unit
    [InlineData("Cel")] // InvalidCastException: no path to base units
    [InlineData("m٢")] // FormatException: non-ASCII exponent digit
    [InlineData("m40000")] // OverflowException: exponent beyond Int16
    public void GivenAUnitTheUcumLibraryCannotHandle_WhenConverting_ThenItIsReportedAsIncompatible(string unit)
    {
        // Arrange
        var converter = QuantityUnitConverter.Instance;
        var metre = new FhirQuantity(1m, "m");
        var odd = new FhirQuantity(1m, unit);

        // Act & Assert
        converter.IsCompatible("m", unit).ShouldBeFalse();
        converter.Convert(1m, unit, "m").ShouldBeNull();
        converter.GetDimensionality(unit).ShouldBeNull();
        converter.Multiply(odd, metre).ShouldBeNull();
        converter.Divide(odd, metre).ShouldBeNull();
    }

    /// <summary>
    /// One of a unit this small underflows UCUM's decimal arithmetic to zero, which the conversion would then
    /// divide by. That is a conversion the algebra cannot represent, not a <see cref="DivideByZeroException"/>.
    /// </summary>
    [Theory]
    [InlineData("m2", "fm2")]
    [InlineData("m3", "pm3")]
    [InlineData("m2", "b")]
    public void GivenATargetUnitTooSmallForUcumArithmetic_WhenConverting_ThenTheConversionFails(string from, string to)
    {
        // Arrange
        var converter = QuantityUnitConverter.Instance;

        // Act & Assert
        converter.IsCompatible(from, to).ShouldBeTrue();
        converter.Convert(2m, from, to).ShouldBeNull();
        converter.Divide(new FhirQuantity(2m, from), new FhirQuantity(1m, to)).ShouldBeNull();
    }

    [Fact]
    public void GivenAnOrdinarySmallerTargetUnit_WhenConverting_ThenTheValueIsScaled()
    {
        // Arrange
        var converter = QuantityUnitConverter.Instance;

        // Act & Assert
        converter.Convert(2m, "m2", "cm2").ShouldBe(20_000m);
        converter.Convert(0m, "cm2", "m2").ShouldBe(0m);
        converter.Divide(new FhirQuantity(2m, "m2"), new FhirQuantity(1m, "cm2"))!.Value.ShouldBe(20_000m);
    }

    [Theory]
    [InlineData("fm2", "m2")]
    [InlineData("pm3", "m3")]
    [InlineData("b", "m2")]
    public void GivenANonzeroSourceTooSmallForUcumArithmetic_WhenConverting_ThenTheConversionFails(string from, string to)
    {
        // Arrange
        var converter = QuantityUnitConverter.Instance;

        // Act & Assert
        converter.Convert(1m, from, to).ShouldBeNull();
        converter.Convert(1m, to, from).ShouldBeNull();
        converter.Convert(0m, from, to).ShouldBe(0m);
        converter.Convert(0m, to, from).ShouldBe(0m);
    }

    [Theory]
    [InlineData("0 'fm2' = 0 'm2'", true)]
    [InlineData("0 'm2' = 0 'fm2'", true)]
    [InlineData("0 'pm3' = 0 'm3'", true)]
    [InlineData("0 'm3' = 0 'pm3'", true)]
    [InlineData("0 'b' = 0 'm2'", true)]
    [InlineData("0 'm2' = 0 'b'", true)]
    [InlineData("0 'fm2' < 0 'm2'", false)]
    [InlineData("0 'm2' < 0 'fm2'", false)]
    [InlineData("1 'fm2' = 0 'm2'", false)]
    [InlineData("0 'm2' = 1 'fm2'", false)]
    [InlineData("0 'm3' < 1 'pm3'", true)]
    [InlineData("1 'pm3' > 0 'm3'", true)]
    [InlineData("0 'pm2' = 0 'Mm2'", true)]
    [InlineData("0 'Mm2' = 0 'pm2'", true)]
    [InlineData("1 'pm2' = 0 'Mm2'", false)]
    [InlineData("0 'Mm2' = 1 'pm2'", false)]
    public void GivenZeroQuantitiesWithAUnitTooSmallForUcumArithmetic_WhenComparing_ThenBothOrdersAgree(string expression, bool expected)
    {
        // Act & Assert
        Evaluate(expression).Single().Value.ShouldBe(expected);
    }

    [Theory]
    [InlineData("(0 'm2' | 1 'fm2').min() = 0 'm2'")]
    [InlineData("(1 'fm2' | 0 'm2').min() = 0 'm2'")]
    [InlineData("(0 'Mm2' | 1 'pm2').min() = 0 'Mm2'")]
    [InlineData("(1 'pm2' | 0 'Mm2').min() = 0 'Mm2'")]
    public void GivenZeroAndNonZeroQuantitiesWithUnderflowingUnit_WhenTakingMin_ThenBothOrdersReturnZero(string expression)
    {
        // Act & Assert
        Evaluate(expression).Single().Value.ShouldBe(true);
    }

    [Theory]
    [InlineData("(0 'pm2' | 0 'Mm2').count()", 1)]
    [InlineData("(0 'Mm2' | 0 'pm2').count()", 1)]
    [InlineData("(0 'pm2'.combine(0 'Mm2')).distinct().count()", 1)]
    [InlineData("(0 'Mm2'.combine(0 'pm2')).distinct().count()", 1)]
    public void GivenZeroQuantitiesWithExtremeScaleRatio_WhenDeduplicating_ThenBothOrdersMatchEquality(string expression, int expectedCount)
    {
        // Act & Assert
        Evaluate(expression).Single().Value.ShouldBe(expectedCount);
    }

    [Theory]
    [InlineData("0.1 'g' ~ 0 'mg'", false)]
    [InlineData("0 'mg' ~ 0.1 'g'", false)]
    [InlineData("0.01 'km2' = 1 'pm2'", false)]
    [InlineData("1 'pm2' = 0.01 'km2'", false)]
    [InlineData("(1 'pm2' | 0.01 'km2').max() = 0.01 'km2'", true)]
    [InlineData("(0.01 'km2' | 1 'pm2').max() = 0.01 'km2'", true)]
    [InlineData("(1 'm2' | 0 'fm2').sort().first() = 0 'fm2'", true)]
    [InlineData("(0 'fm2' | 1 'm2').sort().first() = 0 'fm2'", true)]
    [InlineData("(0 'fm2' | (-1 'fm2')).sort().first() = -1 'fm2'", true)]
    [InlineData("((-1 'fm2') | 0 'fm2').sort().first() = -1 'fm2'", true)]
    [InlineData("(1 'm2' | 0 'fm2' | (-1 'fm2')).sort().first() = -1 'fm2'", true)]
    [InlineData("((-1 'fm2') | 0 'fm2' | 1 'm2').sort().last() = 1 'm2'", true)]
    [InlineData("(0 'fm2' | (-0.00001 'pm2')).sort().first() = -0.00001 'pm2'", true)]
    [InlineData("((-0.00001 'pm2') | 0 'fm2').sort().first() = -0.00001 'pm2'", true)]
    public void GivenExtremeAndScaledQuantities_WhenEquatingComparingOrSorting_ThenBothOrdersAgree(string expression, bool expected)
    {
        // Act & Assert
        Evaluate(expression).Single().Value.ShouldBe(expected);
    }

    /// <summary>
    /// When aligning units requires dividing by or canonicalising a unit too small for UCUM's decimal arithmetic,
    /// conversion returns null and the comparison or division yields empty rather than throwing DivideByZeroException.
    /// </summary>
    [Theory]
    [InlineData("1 'fm2' < 1 'm2'")]
    [InlineData("1 'm2' > 1 'fm2'")]
    [InlineData("1 'fm2' >= 1 'm2'")]
    [InlineData("1 'fm2' = 1 'm2'")]
    [InlineData("1 'pm3' != 1 'm3'")]
    [InlineData("1 'm3' != 1 'pm3'")]
    [InlineData("1 'm3' / 1 'pm3'")]
    [InlineData("1 'm2' / 1 'b'")]
    public void GivenAnOperandUnitTooSmallForUcumArithmetic_WhenComparingOrDividing_ThenTheResultIsEmpty(string expression)
    {
        // Act & Assert
        Evaluate(expression).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("(1 'm2' | 1 'fm2').count()", 2)]
    [InlineData("(1 'fm2' | 1 'm2').count()", 2)]
    [InlineData("(1 'b' | 1 'm2' | 1 'fm2').distinct().count()", 3)]
    [InlineData("(1 'm2' | 10000 'cm2').count()", 1)]
    public void GivenAUnitTooSmallForUcumArithmetic_WhenUnioned_ThenTheQuantitiesStayDistinctItems(string expression, int expected)
    {
        // Act & Assert
        Evaluate(expression).Single().Value.ShouldBe(expected);
    }

    private List<IElement> Evaluate(string expression) =>
        _evaluator.Evaluate(FunctionHelpers.CreateInteger(0), _parser.Parse(expression)).ToList();
}
