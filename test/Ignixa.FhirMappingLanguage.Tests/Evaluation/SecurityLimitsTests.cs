/* Copyright (c) 2025, Ignixa Contributors */

using Shouldly;
using Ignixa.Abstractions;
using Ignixa.FhirMappingLanguage.Evaluation;
using Ignixa.FhirMappingLanguage.Expressions;
using Xunit;

namespace Ignixa.FhirMappingLanguage.Tests.Evaluation;

public class SecurityLimitsTests
{
    #region MaxRecursionDepth

    [Fact]
    public void GivenCircularGroupCalls_WhenMaxRecursionDepthExceeded_ThenThrowsMappingExecutionException()
    {
        // Arrange
        var options = new MappingEvaluatorOptions
        {
            MaxRecursionDepth = 5
        };

        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups:
            [
                new GroupExpression(
                    name: "GroupA",
                    parameters: [],
                    extends: null,
                    rules:
                    [
                        new RuleExpression(
                            name: "callB",
                            sources: [],
                            targets: [],
                            dependent: new GroupInvocationExpression(
                                groupName: "GroupB",
                                arguments: []))
                    ]),
                new GroupExpression(
                    name: "GroupB",
                    parameters: [],
                    extends: null,
                    rules:
                    [
                        new RuleExpression(
                            name: "callA",
                            sources: [],
                            targets: [],
                            dependent: new GroupInvocationExpression(
                                groupName: "GroupA",
                                arguments: []))
                    ])
            ]);

        var evaluator = new MappingEvaluator(options);
        var context = new MappingContext();

        // Act
        var act = () => evaluator.Execute(map, context);

        // Assert
        var ex = Should.Throw<MappingExecutionException>(act);
        ex.Message.ShouldContain("Maximum recursion depth exceeded");
        ex.Message.ShouldContain("Check for circular group calls");
    }

    [Fact]
    public void GivenDeepGroupHierarchy_WhenWithinLimit_ThenExecutesSuccessfully()
    {
        // Arrange - Create a deep hierarchy that's within the limit
        var options = new MappingEvaluatorOptions
        {
            MaxRecursionDepth = 10
        };

        // Create groups: Group0 -> Group1 -> Group2 -> ... -> Group5
        var groups = new List<GroupExpression>();
        for (int i = 5; i >= 0; i--)
        {
            var dependent = i < 5
                ? new GroupInvocationExpression($"Group{i + 1}", [])
                : null;

            groups.Add(new GroupExpression(
                name: $"Group{i}",
                parameters: [],
                extends: null,
                rules:
                [
                    new RuleExpression(
                        name: $"rule{i}",
                        sources: [],
                        targets: [],
                        dependent: dependent)
                ]));
        }

        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups: groups);

        var evaluator = new MappingEvaluator(options);
        var context = new MappingContext();

        // Act
        var act = () => evaluator.Execute(map, context);

        // Assert - Should not throw
        Should.NotThrow(act);
    }

    #endregion

    #region MaxElementsCreated

    [Fact]
    public void GivenManyElementsCreated_WhenMaxElementsExceeded_ThenThrowsMappingExecutionException()
    {
        // Arrange
        var options = new MappingEvaluatorOptions
        {
            MaxElementsCreated = 10
        };

        // Create a map that tries to create many elements via literal values
        var targets = new List<TargetExpression>();
        for (int i = 0; i < 15; i++)
        {
            targets.Add(new TargetExpression(
                context: new IdentifierExpression("tgt"),
                variable: $"var{i}",
                transform: new LiteralExpression($"value{i}"),
                listMode: null));
        }

        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups:
            [
                new GroupExpression(
                    name: "Main",
                    parameters:
                    [
                        new ParameterExpression(ParameterMode.Source, "src", "Patient"),
                        new ParameterExpression(ParameterMode.Target, "tgt", "Bundle")
                    ],
                    extends: null,
                    rules:
                    [
                        new RuleExpression(
                            name: "createMany",
                            sources:
                            [
                                new SourceExpression(
                                    context: new IdentifierExpression("src"),
                                    variable: "s",
                                    type: null,
                                    condition: null,
                                    check: null,
                                    log: null,
                                    defaultValue: null,
                                    cardinality: new Cardinality(1, 1))
                            ],
                            targets: targets,
                            dependent: null)
                    ])
            ]);

        var evaluator = new MappingEvaluator(options);
        var context = new MappingContext();
        context.SetSource("src", new TestElement("Patient", "src"));
        context.SetTarget("tgt", new TestElement("Bundle", "tgt"));

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        Should.Throw<MappingExecutionException>(act).Message.ShouldContain("Maximum elements created exceeded");
    }

    [Fact]
    public void GivenElementCreationWithinLimit_WhenExecuted_ThenSucceeds()
    {
        // Arrange
        var options = new MappingEvaluatorOptions
        {
            MaxElementsCreated = 100
        };

        var targets = new List<TargetExpression>();
        for (int i = 0; i < 5; i++)
        {
            targets.Add(new TargetExpression(
                context: new IdentifierExpression("tgt"),
                variable: $"var{i}",
                transform: new LiteralExpression($"value{i}"),
                listMode: null));
        }

        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups:
            [
                new GroupExpression(
                    name: "Main",
                    parameters:
                    [
                        new ParameterExpression(ParameterMode.Source, "src", "Patient"),
                        new ParameterExpression(ParameterMode.Target, "tgt", "Bundle")
                    ],
                    extends: null,
                    rules:
                    [
                        new RuleExpression(
                            name: "createFew",
                            sources:
                            [
                                new SourceExpression(
                                    context: new IdentifierExpression("src"),
                                    variable: "s",
                                    type: null,
                                    condition: null,
                                    check: null,
                                    log: null,
                                    defaultValue: null,
                                    cardinality: new Cardinality(1, 1))
                            ],
                            targets: targets,
                            dependent: null)
                    ])
            ]);

        var evaluator = new MappingEvaluator(options);
        var context = new MappingContext();
        context.SetSource("src", new TestElement("Patient", "src"));
        context.SetTarget("tgt", new TestElement("Bundle", "tgt"));

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        Should.NotThrow(act);
    }

    #endregion

    #region MaxErrorsCollected

    [Fact]
    public void GivenManyErrors_WhenMaxErrorsCollectedExceeded_ThenThrowsMappingExecutionException()
    {
        // Arrange
        var options = new MappingEvaluatorOptions
        {
            ErrorMode = ErrorMode.Lenient,
            MaxErrorsCollected = 5
        };

        // Create rules that will fail (referencing non-existent properties with required cardinality)
        var rules = new List<RuleExpression>();
        for (int i = 0; i < 10; i++)
        {
            rules.Add(new RuleExpression(
                name: $"failingRule{i}",
                sources:
                [
                    new SourceExpression(
                        context: new QualifiedIdentifierExpression(
                            new IdentifierExpression("src"),
                            $"nonExistent{i}"),
                        variable: $"v{i}",
                        type: null,
                        condition: null,
                        check: null,
                        log: null,
                        defaultValue: null,
                        cardinality: new Cardinality(1, 1)) // Require exactly 1
                ],
                targets: [],
                dependent: null));
        }

        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups:
            [
                new GroupExpression(
                    name: "Main",
                    parameters:
                    [
                        new ParameterExpression(ParameterMode.Source, "src", "Patient")
                    ],
                    extends: null,
                    rules: rules)
            ]);

        var evaluator = new MappingEvaluator(options);
        var context = new MappingContext
        {
            ErrorMode = ErrorMode.Lenient
        };
        context.SetSource("src", new TestElement("Patient", "src"));

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        var ex = Should.Throw<MappingExecutionException>(act);
        ex.Message.ShouldContain("Maximum errors collected");
        ex.Message.ShouldContain("prevent memory exhaustion");
    }

    [Fact]
    public void GivenErrorsWithinLimit_WhenExecutedInLenientMode_ThenCollectsErrors()
    {
        // Arrange
        var options = new MappingEvaluatorOptions
        {
            ErrorMode = ErrorMode.Lenient,
            MaxErrorsCollected = 10
        };

        var rules = new List<RuleExpression>
        {
            new RuleExpression(
                name: "failingRule1",
                sources:
                [
                    new SourceExpression(
                        context: new QualifiedIdentifierExpression(
                            new IdentifierExpression("src"),
                            "nonExistent1"),
                        variable: "v1",
                        type: null,
                        condition: null,
                        check: null,
                        log: null,
                        defaultValue: null,
                        cardinality: new Cardinality(1, 1))
                ],
                targets: [],
                dependent: null),
            new RuleExpression(
                name: "failingRule2",
                sources:
                [
                    new SourceExpression(
                        context: new QualifiedIdentifierExpression(
                            new IdentifierExpression("src"),
                            "nonExistent2"),
                        variable: "v2",
                        type: null,
                        condition: null,
                        check: null,
                        log: null,
                        defaultValue: null,
                        cardinality: new Cardinality(1, 1))
                ],
                targets: [],
                dependent: null)
        };

        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups:
            [
                new GroupExpression(
                    name: "Main",
                    parameters:
                    [
                        new ParameterExpression(ParameterMode.Source, "src", "Patient")
                    ],
                    extends: null,
                    rules: rules)
            ]);

        var evaluator = new MappingEvaluator(options);
        var context = new MappingContext
        {
            ErrorMode = ErrorMode.Lenient
        };
        context.SetSource("src", new TestElement("Patient", "src"));

        // Act
        evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        context.Errors.Count.ShouldBe(2);
        context.Errors[0].RuleName.ShouldBe("failingRule1");
        context.Errors[1].RuleName.ShouldBe("failingRule2");
    }

    #endregion

    #region Error Message Context

    [Fact]
    public void GivenRecursionLimitError_WhenThrown_ThenIncludesGroupName()
    {
        // Arrange
        var options = new MappingEvaluatorOptions
        {
            MaxRecursionDepth = 2
        };

        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups:
            [
                new GroupExpression(
                    name: "RecursiveGroup",
                    parameters: [],
                    extends: null,
                    rules:
                    [
                        new RuleExpression(
                            name: "recurse",
                            sources: [],
                            targets: [],
                            dependent: new GroupInvocationExpression("RecursiveGroup", []))
                    ])
            ]);

        var evaluator = new MappingEvaluator(options);
        var context = new MappingContext();

        // Act
        var act = () => evaluator.Execute(map, context);

        // Assert
        var exception = Should.Throw<MappingExecutionException>(act);
        exception.Message.ShouldContain("Check for circular group calls");
        exception.Message.ShouldContain("RecursiveGroup");
    }

    [Fact]
    public void GivenElementCreationLimitError_WhenThrown_ThenIncludesLimit()
    {
        // Arrange
        var options = new MappingEvaluatorOptions
        {
            MaxElementsCreated = 3
        };

        var targets = new List<TargetExpression>();
        for (int i = 0; i < 5; i++)
        {
            targets.Add(new TargetExpression(
                context: new IdentifierExpression("tgt"),
                variable: $"var{i}",
                transform: new LiteralExpression($"value{i}"),
                listMode: null));
        }

        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups:
            [
                new GroupExpression(
                    name: "Main",
                    parameters:
                    [
                        new ParameterExpression(ParameterMode.Source, "src", "Patient"),
                        new ParameterExpression(ParameterMode.Target, "tgt", "Bundle")
                    ],
                    extends: null,
                    rules:
                    [
                        new RuleExpression(
                            name: "create",
                            sources:
                            [
                                new SourceExpression(
                                    context: new IdentifierExpression("src"),
                                    variable: "s",
                                    type: null,
                                    condition: null,
                                    check: null,
                                    log: null,
                                    defaultValue: null,
                                    cardinality: new Cardinality(1, 1))
                            ],
                            targets: targets,
                            dependent: null)
                    ])
            ]);

        var evaluator = new MappingEvaluator(options);
        var context = new MappingContext();
        context.SetSource("src", new TestElement("Patient", "src"));
        context.SetTarget("tgt", new TestElement("Bundle", "tgt"));

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        var exception = Should.Throw<MappingExecutionException>(act);
        exception.Message.ShouldContain("Maximum elements created exceeded");
        exception.Message.ShouldContain("(3)");
    }

    #endregion

    #region FHIRPath evaluation limits

    [Fact]
    public void GivenAWhereConditionThatExceedsTheFhirPathLimits_WhenExecutedInLenientMode_ThenTheLimitPropagates()
    {
        // Arrange - guard (new behaviour, not a regression): lenient mode recorded the limit as a rule error and carried on to the next rule,
        // so a map could exhaust the budget once per rule. A limit is a capacity outcome, not a data error.
        var forty = "(" + string.Join(" | ", Enumerable.Range(1, 40)) + ")";
        var crossProduct = $"{forty}.select({forty}.select({forty}.select({forty}))).count() > 0";
        var map = new MapExpression(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups:
            [
                new GroupExpression(
                    name: "Main",
                    parameters: [new ParameterExpression(ParameterMode.Source, "src", "Patient")],
                    extends: null,
                    rules:
                    [
                        new RuleExpression(
                            name: "expensiveCondition",
                            sources:
                            [
                                new SourceExpression(
                                    context: new QualifiedIdentifierExpression(new IdentifierExpression("src"), "id"),
                                    variable: "v",
                                    type: null,
                                    condition: new FhirPathExpression(crossProduct),
                                    check: null,
                                    log: null,
                                    defaultValue: null,
                                    cardinality: null)
                            ],
                            targets: [],
                            dependent: null)
                    ])
            ]);

        var evaluator = new MappingEvaluator(new MappingEvaluatorOptions
        {
            ErrorMode = ErrorMode.Lenient,
            FhirPathTimeout = TimeSpan.FromMilliseconds(50),
        });
        var context = new MappingContext { ErrorMode = ErrorMode.Lenient };
        var source = new TestElement("Patient", "src");
        source.AddChild("id", new TestElement("id", "id", "p1"));
        context.SetSource("src", source);

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        Should.Throw<Ignixa.FhirPath.Evaluation.FhirPathResourceLimitExceededException>(act);
        context.Errors.ShouldBeEmpty();
    }

    [Fact]
    public void GivenTheLargestFhirPathTimeout_WhenAConditionSpansSeveralCheckIntervals_ThenTheRuleRuns()
    {
        // Arrange - the option is forwarded as the FHIRPath time limit; TimeSpan.MaxValue used to overflow the deadline
        // into one that had already passed at the first check.
        var forty = "(" + string.Join(" | ", Enumerable.Range(1, 40)) + ")";
        var map = SingleGroupMap(
            [new ParameterExpression(ParameterMode.Source, "src", "Patient")],
            new RuleExpression(
                name: "condition",
                sources:
                [
                    new SourceExpression(
                        context: new QualifiedIdentifierExpression(new IdentifierExpression("src"), "id"),
                        variable: "v",
                        type: null,
                        condition: new FhirPathExpression($"{forty}.select({forty}).count() = 1600"),
                        check: null,
                        log: null,
                        defaultValue: null,
                        cardinality: new Cardinality(1, 1))
                ],
                targets: [],
                dependent: null));
        var evaluator = new MappingEvaluator(new MappingEvaluatorOptions { FhirPathTimeout = TimeSpan.MaxValue });
        var context = new MappingContext();
        var source = new TestElement("Patient", "src");
        source.AddChild("id", new TestElement("id", "id", "p1"));
        context.SetSource("src", source);

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        Should.NotThrow(act);
        context.Errors.ShouldBeEmpty();
    }

    [Fact]
    public void GivenRecursionBeyondTheLimit_WhenExecutedInLenientMode_ThenTheRecursionLimitEscapesAndNoLaterRuleRuns()
    {
        // Arrange
        var evaluated = new List<string>();
        var map = SingleGroupMap(
            parameters: [],
            new RuleExpression(
                name: "recurse",
                sources: [],
                targets: [],
                dependent: new GroupInvocationExpression("Main", [])),
            AfterRule());
        var evaluator = new MappingEvaluator(new MappingEvaluatorOptions { ErrorMode = ErrorMode.Lenient, MaxRecursionDepth = 3 });
        var context = RecordingLenientContext(evaluated);

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        Should.Throw<MappingExecutionException>(act).Code.ShouldBe("MAX_RECURSION_EXCEEDED");
        context.Errors.ShouldBeEmpty();
        evaluated.ShouldBeEmpty();
    }

    [Fact]
    public void GivenElementCreationBeyondTheLimit_WhenExecutedInLenientMode_ThenTheElementLimitEscapesAndNoLaterRuleRuns()
    {
        // Arrange
        var evaluated = new List<string>();
        var targets = Enumerable.Range(0, 5)
            .Select(i => new TargetExpression(
                context: new IdentifierExpression("tgt"),
                variable: $"var{i}",
                transform: new LiteralExpression($"value{i}"),
                listMode: null))
            .ToList();
        var map = SingleGroupMap(
            [new ParameterExpression(ParameterMode.Source, "src", "Patient"), new ParameterExpression(ParameterMode.Target, "tgt", "Bundle")],
            new RuleExpression(name: "createMany", sources: [SourceOf("src")], targets: targets, dependent: null),
            AfterRule());
        var evaluator = new MappingEvaluator(new MappingEvaluatorOptions { ErrorMode = ErrorMode.Lenient, MaxElementsCreated = 3 });
        var context = RecordingLenientContext(evaluated);
        context.SetSource("src", new TestElement("Patient", "src"));
        context.SetTarget("tgt", new TestElement("Bundle", "tgt"));

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        Should.Throw<MappingExecutionException>(act).Code.ShouldBe("MAX_ELEMENTS_EXCEEDED");
        context.Errors.ShouldBeEmpty();
        evaluated.ShouldNotContain("after");
    }

    [Fact]
    public void GivenDistinctTargetExpressionFailures_WhenExecutedInLenientMode_ThenTheErrorListStopsAtItsLimit()
    {
        // Arrange
        var evaluated = new List<string>();
        var rules = Enumerable.Range(0, 10)
            .Select(i => new RuleExpression(
                name: $"failingTarget{i}",
                sources: [SourceOf("src")],
                targets: [new TargetExpression(new IdentifierExpression("tgt"), $"var{i}", new FhirPathExpression($"fail{i}"), listMode: null)],
                dependent: null))
            .ToArray();
        var map = SingleGroupMap(
            [new ParameterExpression(ParameterMode.Source, "src", "Patient"), new ParameterExpression(ParameterMode.Target, "tgt", "Bundle")],
            rules);
        var evaluator = new MappingEvaluator(new MappingEvaluatorOptions { ErrorMode = ErrorMode.Lenient, MaxErrorsCollected = 3 });
        var context = new MappingContext { ErrorMode = ErrorMode.Lenient };
        context.FhirPathEvaluator = (expression, _) =>
        {
            evaluated.Add(expression);
            throw new InvalidOperationException($"cannot evaluate {expression}");
        };
        context.SetSource("src", new TestElement("Patient", "src"));
        context.SetTarget("tgt", new TestElement("Bundle", "tgt"));

        // Act
        var act = () => evaluator.ExecuteGroup(map, "Main", context);

        // Assert
        Should.Throw<MappingExecutionException>(act).Code.ShouldBe("MAX_ERRORS_EXCEEDED");
        context.Errors.Count.ShouldBe(3);
        context.Errors.Select(e => e.RuleName).ShouldBe(["failingTarget0", "failingTarget1", "failingTarget2"]);
        evaluated.Count.ShouldBe(4);
    }

    [Fact]
    public void GivenAFullErrorList_WhenTheSameFailureRecurs_ThenItIsDeduplicatedAndTheLimitEndsWithTheCall()
    {
        // Arrange
        var evaluator = new MappingEvaluator(new MappingEvaluatorOptions { ErrorMode = ErrorMode.Lenient, MaxErrorsCollected = 1 });
        var context = new MappingContext { ErrorMode = ErrorMode.Lenient };
        context.SetSource("src", new TestElement("Patient", "src"));
        context.FhirPathEvaluator = (_, _) =>
        {
            context.AddError("duplicate");
            context.AddError("duplicate");
            return [];
        };
        var map = SingleGroupMap([new ParameterExpression(ParameterMode.Source, "src", "Patient")], AfterRule());

        // Act
        evaluator.ExecuteGroup(map, "Main", context);
        context.AddError("outside evaluation");

        // Assert
        context.Errors.Select(error => error.Message).ShouldBe(["duplicate", "outside evaluation"]);
    }

    private static MapExpression SingleGroupMap(List<ParameterExpression> parameters, params RuleExpression[] rules) =>
        new(
            url: "http://example.org/map",
            identifier: "TestMap",
            uses: [],
            imports: [],
            groups: [new GroupExpression(name: "Main", parameters: parameters, extends: null, rules: rules)]);

    private static SourceExpression SourceOf(string name, Expression? context = null) =>
        new(
            context: context ?? new IdentifierExpression(name),
            variable: "s",
            type: null,
            condition: null,
            check: null,
            log: null,
            defaultValue: null,
            cardinality: null);

    // Its source is a FHIRPath expression the recording evaluator logs, so a test can tell whether it ran.
    private static RuleExpression AfterRule() =>
        new(name: "after", sources: [SourceOf("after", new FhirPathExpression("after"))], targets: [], dependent: null);

    private static MappingContext RecordingLenientContext(List<string> evaluated) =>
        new()
        {
            ErrorMode = ErrorMode.Lenient,
            FhirPathEvaluator = (expression, _) =>
            {
                evaluated.Add(expression);
                return [];
            },
        };

    #endregion

    #region Helper Classes

    private class TestElement : IElement
    {
        private readonly Dictionary<string, List<IElement>> _children = new();

        public TestElement(string instanceType, string name, object? value = null)
        {
            InstanceType = instanceType;
            Name = name;
            Value = value;
        }

        public string Name { get; }
        public string InstanceType { get; }
        public object? Value { get; }
        public string Location => $"{InstanceType}.{Name}";
        public IType? Type => null;
        public bool HasPrimitiveValue => Value != null;

        public void AddChild(string propertyName, IElement child)
        {
            if (!_children.ContainsKey(propertyName))
            {
                _children[propertyName] = [];
            }
            _children[propertyName].Add(child);
        }

        public IReadOnlyList<IElement> Children(string? name = null)
        {
            if (name == null)
            {
                return _children.Values.SelectMany(x => x).ToList();
            }

            return _children.TryGetValue(name, out var children) ? children : [];
        }

        public T? Meta<T>() where T : class => null;
    }

    #endregion
}
