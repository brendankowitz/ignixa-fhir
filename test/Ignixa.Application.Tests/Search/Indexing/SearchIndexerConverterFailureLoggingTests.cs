// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.Indexing.Converters;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;

namespace Ignixa.Application.Tests.Search.Indexing;

/// <summary>
/// <see cref="ElementSearchIndexer"/> deliberately contains any exception a converter or FHIRPath
/// evaluation raises, so one bad value never fails the whole write (see
/// <see cref="SearchIndexerFailureContainmentTests"/>). Before this fix, that containment logged
/// everything identically: a bad literal a converter is expected to reject, an unimplemented FHIRPath
/// function, and a genuine <see cref="NullReferenceException"/> in the converter's own code all became
/// the same Warning-level "skipping this value" line, indistinguishable from "matched nothing".
/// <para>
/// These tests pin that a converter bug is now logged differently from an expected rejection - at
/// <see cref="LogLevel.Error"/> instead of <see cref="LogLevel.Warning"/> - while the write still
/// survives it. They exercise <see cref="ElementSearchIndexer"/> directly with a fake converter
/// manager so the exception type reaching <c>ConvertOrLog</c> is fully controlled, rather than relying
/// on locating a real converter with a real defect.
/// </para>
/// </summary>
public class SearchIndexerConverterFailureLoggingTests
{
    private readonly IFhirSchemaProvider _schemaProvider = new R4CoreSchemaProvider();
    private readonly SearchParameterDefinitionManager _searchParameterDefinitionManager;

    public SearchIndexerConverterFailureLoggingTests()
    {
        _searchParameterDefinitionManager = new SearchParameterDefinitionManager(
            _schemaProvider,
            NullLogger<SearchParameterDefinitionManager>.Instance);
    }

    [Fact]
    public void GivenAConverterThatThrowsANullReferenceException_WhenIndexed_ThenTheFailureIsLoggedAtErrorNotWarning()
    {
        // Arrange - a NullReferenceException from a converter is a code defect, not a data-quality
        // problem. It must not be logged the same way as an expression the converter is designed to
        // reject.
        var recordingLogger = new RecordingLogger();
        var indexer = CreateIndexer(new NullReferenceException("simulated converter bug"), recordingLogger);
        var patient = PatientJson();
        var element = patient.ToElement(_schemaProvider);

        // Act
        var indices = Should.NotThrow(() => indexer.Extract(element));

        // Assert - contained (no entries for the parameters the throwing converter served), but the
        // log level is what makes this defect distinguishable from "the expression matched nothing".
        // Every non-composite Patient search parameter with an expression that produces a value here
        // (e.g. "gender", and the boolean-valued "deceased") routes through the same throwing
        // converter, so every recorded entry - not just one - must carry the defect classification.
        indices.Select(i => i.SearchParameter.Code).ShouldNotContain("gender");
        recordingLogger.Entries.ShouldNotBeEmpty();
        recordingLogger.Entries.ShouldAllBe(e => e.Level == LogLevel.Error);
        recordingLogger.Entries.ShouldAllBe(e => e.ExceptionType == nameof(NullReferenceException));
    }

    [Fact]
    public void GivenAConverterThatThrowsAnInvalidCastException_WhenIndexed_ThenTheFailureIsLoggedAtErrorNotWarning()
    {
        // Arrange - same code-defect category as the NullReferenceException case above, different
        // exception type, same requirement: it must surface distinctly from an expected rejection.
        var recordingLogger = new RecordingLogger();
        var indexer = CreateIndexer(new InvalidCastException("simulated converter bug"), recordingLogger);
        var patient = PatientJson();
        var element = patient.ToElement(_schemaProvider);

        // Act
        var indices = Should.NotThrow(() => indexer.Extract(element));

        // Assert
        indices.Select(i => i.SearchParameter.Code).ShouldNotContain("gender");
        recordingLogger.Entries.ShouldNotBeEmpty();
        recordingLogger.Entries.ShouldAllBe(e => e.Level == LogLevel.Error);
        recordingLogger.Entries.ShouldAllBe(e => e.ExceptionType == nameof(InvalidCastException));
    }

    [Fact]
    public void GivenAConverterThatThrowsANotSupportedException_WhenIndexed_ThenTheFailureIsStillLoggedAtWarning()
    {
        // Arrange - the control for the two tests above. An unimplemented FHIRPath function is an
        // expected containment case, not a defect, so it must keep logging at Warning exactly as
        // before. Without this control, the fix above could have silently reclassified every failure
        // as an Error rather than actually distinguishing causes.
        var recordingLogger = new RecordingLogger();
        var indexer = CreateIndexer(new NotSupportedException("simulated unimplemented function"), recordingLogger);
        var patient = PatientJson();
        var element = patient.ToElement(_schemaProvider);

        // Act
        var indices = Should.NotThrow(() => indexer.Extract(element));

        // Assert
        indices.Select(i => i.SearchParameter.Code).ShouldNotContain("gender");
        recordingLogger.Entries.ShouldNotBeEmpty();
        recordingLogger.Entries.ShouldAllBe(e => e.Level == LogLevel.Warning);
        recordingLogger.Entries.ShouldAllBe(e => e.ExceptionType == nameof(NotSupportedException));
    }

    [Fact]
    public void GivenAConverterThatThrowsAnArgumentOutOfRangeException_WhenIndexed_ThenTheFailureIsLoggedAtErrorNotWarning()
    {
        // Arrange - ArgumentOutOfRangeException derives from ArgumentException, which IS an expected
        // containment cause, so a predicate matching the base type sweeps this into Warning. It must not:
        // FhirElementToSearchValueConverter<T>.ConvertTo throws exactly this when the converter manager
        // hands it an element whose InstanceType it does not declare - a dispatch defect, which is the
        // case the Error tier exists for. This test is what stops the predicate being "simplified" back
        // to `ex is ArgumentException`.
        var recordingLogger = new RecordingLogger();
        var indexer = CreateIndexer(new ArgumentOutOfRangeException("value"), recordingLogger);
        var patient = PatientJson();
        var element = patient.ToElement(_schemaProvider);

        // Act
        var indices = Should.NotThrow(() => indexer.Extract(element));

        // Assert
        indices.Select(i => i.SearchParameter.Code).ShouldNotContain("gender");
        recordingLogger.Entries.ShouldNotBeEmpty();
        recordingLogger.Entries.ShouldAllBe(e => e.Level == LogLevel.Error);
        recordingLogger.Entries.ShouldAllBe(e => e.ExceptionType == nameof(ArgumentOutOfRangeException));
    }

    [Fact]
    public void GivenAConverterThatThrowsAFormatException_WhenIndexed_ThenTheFailureIsLoggedAtWarning()
    {
        // Arrange - the counterpart control. ConvertOrLog's own summary names the canonical expected
        // failure as a Timing.event that PartialDateTime.Parse rejects, and that throws FormatException.
        // Before the predicate admitted it, malformed patient dates were logged at Error - once per
        // extracted element, with the raw value in the message.
        var recordingLogger = new RecordingLogger();
        var indexer = CreateIndexer(new FormatException("simulated unparseable literal"), recordingLogger);
        var patient = PatientJson();
        var element = patient.ToElement(_schemaProvider);

        // Act
        var indices = Should.NotThrow(() => indexer.Extract(element));

        // Assert
        indices.Select(i => i.SearchParameter.Code).ShouldNotContain("gender");
        recordingLogger.Entries.ShouldNotBeEmpty();
        recordingLogger.Entries.ShouldAllBe(e => e.Level == LogLevel.Warning);
        recordingLogger.Entries.ShouldAllBe(e => e.ExceptionType == nameof(FormatException));
    }

    /// <summary>
    /// The Warning-tier arm that carries the most weight and had no coverage. The FHIRPath function
    /// library signals a refusal it is <em>right</em> to refuse - a malformed call, a non-converging
    /// projection - as <see cref="FhirPathEvaluationException"/>, and on the write path that must be
    /// contained as an expected miss, not surfaced as an indexer bug.
    /// <para>
    /// It only is because <c>IsExpectedEvaluationFailure</c> names <see cref="FhirPathEvaluationException"/>
    /// first, ahead of the <see cref="ArgumentException"/> arm. Those refusals used to be plain
    /// <see cref="ArgumentException"/>s and were admitted by that arm alone; had the predicate been
    /// written to lean on it, converting them would have migrated every one of them from Warning to
    /// Error here, silently, with no test going red. This test removes that dependence on ordering:
    /// deleting the <see cref="FhirPathEvaluationException"/> term now fails, because
    /// <see cref="FhirPathEvaluationException"/> derives from <see cref="InvalidOperationException"/>,
    /// which no arm of the predicate matches.
    /// </para>
    /// </summary>
    [Fact]
    public void GivenAConverterThatThrowsAFhirPathEvaluationException_WhenIndexed_ThenTheFailureIsLoggedAtWarning()
    {
        // Arrange
        var recordingLogger = new RecordingLogger();
        var indexer = CreateIndexer(
            new FhirPathEvaluationException("simulated expression-level refusal"),
            recordingLogger);
        var patient = PatientJson();
        var element = patient.ToElement(_schemaProvider);

        // Act
        var indices = Should.NotThrow(() => indexer.Extract(element));

        // Assert
        indices.Select(i => i.SearchParameter.Code).ShouldNotContain("gender");
        recordingLogger.Entries.ShouldNotBeEmpty();
        recordingLogger.Entries.ShouldAllBe(e => e.Level == LogLevel.Warning);
        recordingLogger.Entries.ShouldAllBe(e => e.ExceptionType == nameof(FhirPathEvaluationException));
    }

    [Fact]
    public void GivenCustomParameterWithLongMultiLineExpression_WhenConverterFails_ThenLogCarriesSingleLineTruncatedExpression()
    {
        // Arrange - a tenant controls the text of a custom search parameter's expression.
        const string customUrl = "http://example.org/fhir/SearchParameter/long-expression";
        var expression = "Patient.name.family\r\n" + new string(' ', 5000) + "| Patient.name.given";
        var customParameter = ResourceJsonNode.Parse($$"""
            {"resourceType":"SearchParameter","id":"long","url":"{{customUrl}}","name":"long","status":"active",
             "code":"long-code","base":["Patient"],"type":"string","expression":{{System.Text.Json.JsonSerializer.Serialize(expression)}}}
            """).ToElement(_schemaProvider);
        _searchParameterDefinitionManager.AddNewSearchParameters([customParameter]);
        _searchParameterDefinitionManager.TryGetSearchParameter(new Uri(customUrl), out var info).ShouldBeTrue();
        info.IsSupported = true;
        info.IsSearchable = true;

        var recordingLogger = new RecordingLogger();
        var indexer = CreateIndexer(new FormatException("simulated unparseable literal"), recordingLogger);
        var element = ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"p1","name":[{"family":"Doe","given":["D"]}]}""")
            .ToElement(_schemaProvider);

        // Act
        indexer.Extract(element);

        // Assert
        recordingLogger.Entries.ShouldContain(e => e.Message.Contains("more characters"));
        recordingLogger.Entries.ShouldAllBe(e => e.Message.Length < 700 && !e.Message.Contains('\r') && !e.Message.Contains('\n'));
    }

    [Fact]
    public void GivenAConverterReturningADeferredReadOnlyList_WhenEnumeratingFails_ThenTheRequestedPolicyApplies()
    {
        static IEnumerator<ISearchValue> PartialResults()
        {
            yield return new TokenSearchValue(null, "first", null);
            throw new FormatException("bad literal");
        }

        var values = Substitute.For<IReadOnlyList<ISearchValue>>();
        values.GetEnumerator().Returns(_ => PartialResults());
        var converter = Substitute.For<IElementToSearchValueConverter>();
        converter.FhirTypes.Returns(["code"]);
        converter.SearchValueType.Returns(typeof(TokenSearchValue));
        converter.ConvertTo(Arg.Any<IElement>()).Returns(values);
        var indexer = new ElementSearchIndexer(
            new SupportedSearchParameterDefinitionManager(_searchParameterDefinitionManager),
            new FhirElementToSearchValueConverterManager([converter]),
            new NullReferenceToElementResolver(),
            new RecordingLogger());
        var patient = PatientJson().ToElement(_schemaProvider);

        var failure = Should.Throw<SearchIndexingException>(() => indexer.Extract(patient, SearchExtractionOptions.Strict));

        failure.Stage.ShouldBe("Conversion");
        failure.InnerException.ShouldBeOfType<FormatException>();
        indexer.Extract(patient).ShouldBeEmpty();
    }

    public static TheoryData<Exception> ConverterFailures =>
    [
        new FormatException("simulated unparseable literal"),
        new FhirPathResourceLimitExceededException("simulated budget exhausted"),
        new NullReferenceException("simulated converter bug"),
    ];

    [Theory]
    [MemberData(nameof(ConverterFailures))]
    public void GivenAConverterThatThrows_WhenIndexedStrictly_ThenItThrowsAConversionFailureWrappingTheCause(Exception failure)
    {
        var indexer = CreateIndexer(failure, new RecordingLogger());

        var exception = Should.Throw<SearchIndexingException>(
            () => indexer.Extract(PatientJson().ToElement(_schemaProvider), SearchExtractionOptions.Strict));

        exception.Stage.ShouldBe("Conversion");
        exception.ResourceType.ShouldBe("Patient");
        exception.InnerException.ShouldBeSameAs(failure);
        exception.Message.ShouldNotContain("simulated");
    }

    [Fact]
    public void GivenAConverterThatThrows_WhenIndexedStrictly_ThenTheFailureIsStillLogged()
    {
        var recordingLogger = new RecordingLogger();
        var indexer = CreateIndexer(new NullReferenceException("simulated converter bug"), recordingLogger);

        Should.Throw<SearchIndexingException>(
            () => indexer.Extract(PatientJson().ToElement(_schemaProvider), SearchExtractionOptions.Strict));

        recordingLogger.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    public static TheoryData<Exception, SearchIndexingFailureMode> OperationFailures => new()
    {
        { new OperationCanceledException(), SearchIndexingFailureMode.LogAndContinue },
        { new OperationCanceledException(), SearchIndexingFailureMode.ThrowOnFailure },
        { new AggregateException(new OperationCanceledException()), SearchIndexingFailureMode.LogAndContinue },
        { new AggregateException(new OperationCanceledException()), SearchIndexingFailureMode.ThrowOnFailure },
        { new OutOfMemoryException(), SearchIndexingFailureMode.LogAndContinue },
        { new OutOfMemoryException(), SearchIndexingFailureMode.ThrowOnFailure },
        { new InsufficientExecutionStackException(), SearchIndexingFailureMode.LogAndContinue },
        { new InsufficientExecutionStackException(), SearchIndexingFailureMode.ThrowOnFailure },
    };

    [Theory]
    [MemberData(nameof(OperationFailures))]
    public void GivenAConverterFailureThatStopsTheOperation_WhenIndexed_ThenItPropagatesUnwrapped(Exception failure, SearchIndexingFailureMode mode)
    {
        var indexer = CreateIndexer(failure, new RecordingLogger());

        var exception = Record.Exception(
            () => indexer.Extract(PatientJson().ToElement(_schemaProvider), new SearchExtractionOptions { FailureMode = mode }));

        exception.ShouldBeSameAs(failure);
    }

    /// <summary>
    /// Builds an indexer whose converter manager always hands back a converter that throws
    /// <paramref name="toThrow"/>, regardless of which FHIR type or search parameter asked for it.
    /// </summary>
    private ElementSearchIndexer CreateIndexer(Exception toThrow, ILogger<ElementSearchIndexer> logger)
    {
        var referenceResolver = new NullReferenceToElementResolver();
        return new ElementSearchIndexer(
            new SupportedSearchParameterDefinitionManager(_searchParameterDefinitionManager),
            new AlwaysThrowingConverterManager(toThrow),
            referenceResolver,
            logger);
    }

    private static ResourceJsonNode PatientJson() => ResourceJsonNode.Parse("""
        {"resourceType":"Patient","id":"p1","gender":"male"}
        """);

    // The indexer logs a contained failure by its exception's type, not with the exception, whose message can
    // quote the value being converted.
    private sealed record LogEntry(LogLevel Level, string Message, string? ExceptionType);

    private sealed class RecordingLogger : ILogger<ElementSearchIndexer>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            Entries.Add(new LogEntry(
                logLevel,
                formatter(state, exception),
                (state as IReadOnlyList<KeyValuePair<string, object?>>)?.FirstOrDefault(field => field.Key == "ExceptionType").Value as string));
        }
    }

    private sealed class NullReferenceToElementResolver : IReferenceToElementResolver
    {
        public IElement Resolve(string reference) => null!;
    }

    private sealed class AlwaysThrowingConverterManager(Exception toThrow) : IElementToSearchValueConverterManager
    {
        public bool TryGetConverter(string fhirType, Type searchValueType, out IElementToSearchValueConverter converter)
        {
            converter = new ThrowingConverter(toThrow);
            return true;
        }
    }

    private sealed class ThrowingConverter(Exception toThrow) : IElementToSearchValueConverter
    {
        public IReadOnlyList<string> FhirTypes { get; } = ["code"];

        public Type SearchValueType => typeof(TokenSearchValue);

        public IEnumerable<ISearchValue> ConvertTo(IElement value) => throw toThrow;
    }
}
