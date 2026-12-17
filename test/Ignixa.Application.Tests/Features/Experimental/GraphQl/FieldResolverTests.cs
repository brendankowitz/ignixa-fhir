// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate;
using Ignixa.Abstractions;
using Ignixa.Application.Features.Experimental.Configuration;
using Ignixa.Application.Features.Experimental.GraphQl.Pipeline;
using Ignixa.Application.Features.Experimental.GraphQl.Resolvers;
using Ignixa.FhirPath;
using Ignixa.Specification.Generated;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace Ignixa.Application.Tests.Features.Experimental.GraphQl;

public class FieldResolverTests
{
    private static readonly IFhirSchemaProvider SchemaProvider = new R4CoreSchemaProvider();

    [Fact]
    public void GivenPrimitiveExtensionElement_WhenFilteringExtensionsByUrl_ThenReturnsMatchingExtension()
    {
        var element = JsonSerializer.Deserialize<JsonElement>(
            """{"extension":[{"url":"http://example.com/a","valueString":"a"},{"url":"http://example.com/b","valueString":"b"}]}""");

        var result = FieldResolver.FilterExtensionsByUrl(element, "http://example.com/b").ToList();

        result.Count.ShouldBe(1);
        FieldResolver.GetStringProperty(result[0], "valueString").ShouldBe("b");
    }

    [Fact]
    public void GivenArrayField_WhenSelectingByIndexShorthand_ThenReturnsSingleElement()
    {
        var items = JsonSerializer.Deserialize<JsonElement>(
            """[{"text":"A"},{"text":"B"},{"text":"C"},{"text":"D"}]""")
            .EnumerateArray().ToList();

        var result = FieldResolver.ApplyFhirPathFilter(items, "$index = 1", SchemaProvider, null).ToList();

        result.Count.ShouldBe(1);
        FieldResolver.GetStringProperty(result[0], "text").ShouldBe("B");
    }

    [Fact]
    public void GivenExistsExpression_WhenFiltering_ThenReturnsMatchingElements()
    {
        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"family":"Smith","given":["John"]}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"given":["Jane"]}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"family":"Doe","given":["Jim"]}"""),
        };

        var result = FieldResolver.ApplyFhirPathFilter(items, "family.exists()", SchemaProvider, "HumanName").ToList();

        result.Count.ShouldBe(2);
        result[0].GetProperty("family").GetString().ShouldBe("Smith");
        result[1].GetProperty("family").GetString().ShouldBe("Doe");
    }

    [Fact]
    public void GivenACancelledRequest_WhenFiltering_ThenTheEvaluationObservesTheToken()
    {
        // The fhirpath argument comes from the request, so its evaluation stops with the request (#531), and the
        // cancellation surfaces as itself rather than as an invalid expression.
        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"family":"Smith","given":["John"]}"""),
        };

        Should.Throw<OperationCanceledException>(() =>
            FieldResolver.ApplyFhirPathFilter(items, "family.exists()", SchemaProvider, "HumanName", new CancellationToken(canceled: true)).ToList());
    }

    [Fact]
    public void GivenIndexExpression_WhenFiltering_ThenReturnsSingleElement()
    {
        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"text":"First"}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"text":"Second"}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"text":"Third"}"""),
        };

        var result = FieldResolver.ApplyFhirPathFilter(items, "$index = 1", SchemaProvider, null).ToList();

        result.Count.ShouldBe(1);
        result[0].GetProperty("text").GetString().ShouldBe("Second");
    }

    [Fact]
    public void GivenInvalidExpression_WhenFiltering_ThenThrowsGraphQLExceptionWithFhirPathInvalidCode()
    {
        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"a":1}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"a":2}"""),
        };

        var ex = Should.Throw<GraphQLException>(() =>
            FieldResolver.ApplyFhirPathFilter(items, "(invalid", SchemaProvider, null).ToList());

        ex.Errors[0].Code.ShouldBe("FHIRPATH_INVALID");
    }

    [Fact]
    public void GivenInvalidExpression_WhenFiltering_ThenDoesNotFailOpen()
    {
        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"status":"active"}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"status":"inactive"}"""),
        };

        Should.Throw<GraphQLException>(() =>
            FieldResolver.ApplyFhirPathFilter(items, "status = 'active'))", SchemaProvider, "Medication").ToList());
    }

    [Fact]
    public void GivenEqualityExpression_WhenFiltering_ThenReturnsMatchingElements()
    {
        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"use":"official","family":"Smith"}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"use":"temp","family":"Jones"}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"use":"official","family":"Doe"}"""),
        };

        var result = FieldResolver.ApplyFhirPathFilter(items, "use = 'official'", SchemaProvider, "HumanName").ToList();

        result.Count.ShouldBe(2);
        result[0].GetProperty("family").GetString().ShouldBe("Smith");
        result[1].GetProperty("family").GetString().ShouldBe("Doe");
    }

    [Fact]
    public void GivenInequalityExpression_WhenFiltering_ThenExcludesMatchingElements()
    {
        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"use":"official","family":"Smith"}"""),
            JsonSerializer.Deserialize<JsonElement>("""{"use":"temp","family":"Jones"}"""),
        };

        var result = FieldResolver.ApplyFhirPathFilter(items, "use != 'official'", SchemaProvider, "HumanName").ToList();

        result.Count.ShouldBe(1);
        result[0].GetProperty("family").GetString().ShouldBe("Jones");
    }

    [Fact]
    public void GivenAnOutOfRangeLiteralLongerThanTheDiagnosticExcerpt_WhenFiltering_ThenNoDiagnosticCarriesTheWholeLiteral()
    {
        // Arrange - the parser's message quotes the literal it could not read, whatever its length.
        var literal = new string('9', 3 * LogSafeText.DefaultMaxLength);
        var items = new[] { JsonSerializer.Deserialize<JsonElement>("""{"a":1}""") };
        var options = new ExperimentalOptions();
        var filter = new FhirGraphQlErrorFilter(Substitute.For<ILogger<FhirGraphQlErrorFilter>>(), Options.Create(options));

        // Act
        var exception = Should.Throw<GraphQLException>(() =>
            FieldResolver.ApplyFhirPathFilter(items, $"a = {literal}", SchemaProvider, null).ToList());
        var reported = filter.OnError(exception.Errors[0]);

        // Assert
        reported.Code.ShouldBe("FHIRPATH_INVALID");
        reported.Message.ShouldBe("Invalid FHIRPath expression.");
        reported.Message.ShouldNotContain(literal);
        reported.Message.Length.ShouldBeLessThan(3 * LogSafeText.DefaultMaxLength);
        var outcome = reported.Extensions.ShouldNotBeNull()["resource"].ShouldBeAssignableTo<JsonNode>().ShouldNotBeNull();
        outcome.ToJsonString().ShouldNotContain(literal);
    }

    [Fact]
    public void GivenAShortOutOfRangeLiteral_WhenFiltering_ThenNoDiagnosticEchoesTheLiteral()
    {
        // Arrange - shorter than LogSafeText.DefaultMaxLength, so truncation alone cannot hide it.
        const string Literal = "123456789012";
        var items = new[] { JsonSerializer.Deserialize<JsonElement>("""{"a":1}""") };
        var options = new ExperimentalOptions();
        var filter = new FhirGraphQlErrorFilter(Substitute.For<ILogger<FhirGraphQlErrorFilter>>(), Options.Create(options));

        // Act
        var exception = Should.Throw<GraphQLException>(() =>
            FieldResolver.ApplyFhirPathFilter(items, $"a = {Literal}", SchemaProvider, null).ToList());
        var reported = filter.OnError(exception.Errors[0]);

        // Assert
        reported.Code.ShouldBe("FHIRPATH_INVALID");
        reported.Message.ShouldBe("Invalid FHIRPath expression.");
        reported.Message.ShouldNotContain(Literal);
        var outcome = reported.Extensions.ShouldNotBeNull()["resource"].ShouldBeAssignableTo<JsonNode>().ShouldNotBeNull();
        outcome.ToJsonString().ShouldNotContain(Literal);
    }

    [Fact]
    public void GivenIndexOutOfRange_WhenFiltering_ThenReturnsEmpty()
    {
        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"text":"Only"}"""),
        };

        var result = FieldResolver.ApplyFhirPathFilter(items, "$index = 5", SchemaProvider, null).ToList();

        result.Count.ShouldBe(0);
    }

    [Fact]
    public void GivenExpressionThatThrowsAtEvaluation_WhenFiltering_ThenThrowsGraphQLExceptionWithFhirPathInvalidCode()
    {
        // Arrange — the expression parses cleanly, but the schema provider throws while the
        // evaluator resolves type metadata, simulating a FHIRPath evaluation-time failure.
        var throwingSchema = Substitute.For<IFhirSchemaProvider>();
        throwingSchema.GetTypeDefinition(Arg.Any<string>())
            .Returns(_ => throw new InvalidOperationException("schema lookup blew up"));

        var items = new[]
        {
            JsonSerializer.Deserialize<JsonElement>("""{"family":"Smith"}"""),
        };

        // Act & Assert — enumeration triggers the per-item evaluation
        var ex = Should.Throw<GraphQLException>(() =>
            FieldResolver.ApplyFhirPathFilter(items, "family.exists()", throwingSchema, "HumanName").ToList());

        ex.Errors[0].Code.ShouldBe("FHIRPATH_INVALID");
        ex.Errors[0].Message.ShouldBe("Error evaluating FHIRPath expression.");
        ex.Errors[0].Exception.ShouldBeNull();
    }

    [Fact]
    public void GivenAnExpressionWhoseEvaluationQuotesASourceValue_WhenFilteringWithExceptionDetails_ThenNoDiagnosticEchoesTheValue()
    {
        // Arrange - matches() compiles the item's own family as a pattern, and the invalid-pattern message quotes it.
        const string SourceValue = "private[";
        var items = new[] { JsonSerializer.Deserialize<JsonElement>($$"""{"family":"{{SourceValue}}"}""") };
        var options = new ExperimentalOptions();
        options.Features.GraphQl.IncludeExceptionDetails = true;
        var filter = new FhirGraphQlErrorFilter(Substitute.For<ILogger<FhirGraphQlErrorFilter>>(), Options.Create(options));

        // Act
        var exception = Should.Throw<GraphQLException>(() =>
            FieldResolver.ApplyFhirPathFilter(items, "family.matches(family)", SchemaProvider, "HumanName").ToList());
        var reported = filter.OnError(exception.Errors[0]);

        // Assert
        reported.Code.ShouldBe("FHIRPATH_INVALID");
        reported.Message.ShouldBe("Error evaluating FHIRPath expression.");
        reported.Exception.ShouldBeNull();
        var outcome = reported.Extensions.ShouldNotBeNull()["resource"].ShouldBeAssignableTo<JsonNode>().ShouldNotBeNull();
        outcome.ToJsonString().ShouldNotContain(SourceValue);
    }

    [Fact]
    public void GivenARegexTimeoutReadingAPatternFromAResourceField_WhenFilteringWithExceptionDetails_ThenNoDiagnosticEchoesTheValue()
    {
        // Arrange - lookahead forces the backtracking engine, which times out on the repeated 'a's and embeds the
        // pattern read from the resource field in the FhirPathResourceLimitExceededException message.
        const string Pattern = "(?=(a+)+b)|private";
        var input = new string('a', 40) + "!";
        var items = new[] { JsonSerializer.Deserialize<JsonElement>($$"""{"family":"{{Pattern}}","text":"{{input}}"}""") };
        var options = new ExperimentalOptions();
        options.Features.GraphQl.IncludeExceptionDetails = true;
        var filter = new FhirGraphQlErrorFilter(Substitute.For<ILogger<FhirGraphQlErrorFilter>>(), Options.Create(options));

        // Act
        var exception = Should.Throw<GraphQLException>(() =>
            FieldResolver.ApplyFhirPathFilter(items, "text.matches(family)", SchemaProvider, "HumanName").ToList());
        var reported = filter.OnError(exception.Errors[0]);

        // Assert
        reported.Code.ShouldBe("FHIRPATH_TOO_COSTLY");
        reported.Message.ShouldBe("FHIRPath expression exceeded an evaluation limit.");
        reported.Exception.ShouldBeNull();
        var outcome = reported.Extensions.ShouldNotBeNull()["resource"].ShouldBeAssignableTo<JsonNode>().ShouldNotBeNull();
        outcome.ToJsonString().ShouldNotContain("private");
    }
}
