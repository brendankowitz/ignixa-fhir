/*
 * Copyright (c) 2025, Ignixa Contributors
 *
 * FhirPath grammar producing parse trees (not AST).
 * Based on FhirPath N1.0 (Normative) specification.
 */

using Ignixa.FhirPath.Parser;
using Ignixa.FhirPath.Parsing.ParseTree;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Superpower;
using Superpower.Model;
using Superpower.Parsers;

namespace Ignixa.FhirPath.Parsing;

/// <summary>
/// Parser grammar for FhirPath expressions producing parse trees.
/// Parse trees are then converted to AST via visitor pattern.
/// </summary>
internal static class FhirPathParseTreeGrammar
{
    private static SourceLocation Loc(Token<FhirPathTokenKind> token) =>
        SourceLocation.From(token);

    private static SourceLocation Loc(Token<FhirPathTokenKind> start, Token<FhirPathTokenKind> end) =>
        SourceLocation.From(start, end);

    private static readonly TokenListParser<FhirPathTokenKind, ConstantParseNode> StringLiteral =
        Token.EqualTo(FhirPathTokenKind.StringLiteral)
            .Select(t => new ConstantParseNode(UnescapeString(t.ToStringValue()), Loc(t)));

    private static readonly TokenListParser<FhirPathTokenKind, ConstantParseNode> IntegerLiteral =
        Token.EqualTo(FhirPathTokenKind.IntegerLiteral)
            .Select(t => new ConstantParseNode(
                ParseNumber<int>(t.ToStringValue(), "integer", t, NumberStyles.Integer), Loc(t)));

    private static readonly TokenListParser<FhirPathTokenKind, ConstantParseNode> LongLiteral =
        Token.EqualTo(FhirPathTokenKind.LongLiteral)
            .Select(t =>
            {
                var value = t.ToStringValue();
                // Remove the 'L' or 'l' suffix before parsing
                var numericPart = value.Substring(0, value.Length - 1);
                return new ConstantParseNode(ParseNumber<long>(numericPart, "long", t, NumberStyles.Integer), Loc(t));
            });

    private static readonly TokenListParser<FhirPathTokenKind, ConstantParseNode> DecimalLiteral =
        Token.EqualTo(FhirPathTokenKind.DecimalLiteral)
            .Select(t => new ConstantParseNode(
                ParseNumber<decimal>(t.ToStringValue(), "decimal", t, NumberStyles.Number), Loc(t)));

    private static readonly TokenListParser<FhirPathTokenKind, ConstantParseNode> BooleanLiteral =
        Token.EqualTo(FhirPathTokenKind.BooleanLiteral)
            .Select(t => new ConstantParseNode(bool.Parse(t.ToStringValue()), Loc(t)));

    private static readonly TokenListParser<FhirPathTokenKind, ConstantParseNode> DateLiteral =
        Token.EqualTo(FhirPathTokenKind.DateLiteral)
            .Select(t => (ConstantParseNode)new TemporalConstantParseNode(t.ToStringValue(), Loc(t)));

    private static readonly TokenListParser<FhirPathTokenKind, ConstantParseNode> DateTimeLiteral =
        Token.EqualTo(FhirPathTokenKind.DateTimeLiteral)
            .Select(t => (ConstantParseNode)new TemporalConstantParseNode(t.ToStringValue(), Loc(t)));

    private static readonly TokenListParser<FhirPathTokenKind, ConstantParseNode> TimeLiteral =
        Token.EqualTo(FhirPathTokenKind.TimeLiteral)
            .Select(t => (ConstantParseNode)new TemporalConstantParseNode(t.ToStringValue(), Loc(t)));

    public static readonly TokenListParser<FhirPathTokenKind, QuantityParseNode> Quantity =
        from valueToken in Token.EqualTo(FhirPathTokenKind.DecimalLiteral)
            .Or(Token.EqualTo(FhirPathTokenKind.IntegerLiteral))
        from unitToken in Token.EqualTo(FhirPathTokenKind.StringLiteral)
        select new QuantityParseNode(
            ParseNumber<decimal>(valueToken.ToStringValue(), "quantity", valueToken, NumberStyles.Number),
            UnescapeString(unitToken.ToStringValue()),
            Loc(valueToken, unitToken));

    private static readonly TokenListParser<FhirPathTokenKind, QuantityParseNode> CalendarDuration =
        from valueToken in Token.EqualTo(FhirPathTokenKind.DecimalLiteral)
            .Or(Token.EqualTo(FhirPathTokenKind.IntegerLiteral))
        from keywordToken in Token.EqualTo(FhirPathTokenKind.Identifier)
            .Where(t => Types.CalendarDuration.IsCalendarKeyword(t.ToStringValue()))
        select new QuantityParseNode(
            ParseNumber<decimal>(valueToken.ToStringValue(), "calendar duration", valueToken, NumberStyles.Number),
            keywordToken.ToStringValue(),  // Preserve keyword form (week, year, etc.) for toString()
            Loc(valueToken, keywordToken));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> Literal =
        CalendarDuration.Select(q => (ParseNode)q).Try()
            .Or(Quantity.Select(q => (ParseNode)q).Try())
            .Or(StringLiteral.Select(c => (ParseNode)c))
            .Or(DateTimeLiteral.Select(c => (ParseNode)c))
            .Or(TimeLiteral.Select(c => (ParseNode)c))
            .Or(DateLiteral.Select(c => (ParseNode)c))
            .Or(BooleanLiteral.Select(c => (ParseNode)c))
            .Or(DecimalLiteral.Select(c => (ParseNode)c))
            .Or(LongLiteral.Select(c => (ParseNode)c))
            .Or(IntegerLiteral.Select(c => (ParseNode)c));

    private static readonly TokenListParser<FhirPathTokenKind, ScopeParseNode> Axis =
        Token.EqualTo(FhirPathTokenKind.Axis)
            .Select(t => new ScopeParseNode(t.ToStringValue().Substring(1), Loc(t)));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> ExternalConstant =
        Token.EqualTo(FhirPathTokenKind.ExternalConstant)
            .Select(t =>
            {
                var raw = t.ToStringValue().Substring(1); // Remove '%'
                // Check if delimited with backticks and remove them
                var isDelimited = raw.Length >= 2 && raw[0] == '`' && raw[raw.Length - 1] == '`';
                var varName = isDelimited ? raw.Substring(1, raw.Length - 2) : raw;
                return (ParseNode)new VariableRefParseNode(varName, isDelimited, Loc(t));
            });

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> ParenthesizedExpression =
        from lparen in Token.EqualTo(FhirPathTokenKind.LeftParen)
        from expr in Parse.Ref(() => NestedExpression!)
        from rparen in Token.EqualTo(FhirPathTokenKind.RightParen)
        select (ParseNode)new ParenthesizedParseNode(expr, Loc(lparen, rparen));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> EmptyCollection =
        from lbrace in Token.EqualTo(FhirPathTokenKind.LeftBrace)
        from rbrace in Token.EqualTo(FhirPathTokenKind.RightBrace)
        select (ParseNode)new EmptyParseNode(Loc(lbrace, rbrace));

    // Instance selector: TypeName { element: value, element: value, ... }
    // or empty initializer: TypeName {:}
    private static TokenListParser<FhirPathTokenKind, ParseNode> InstanceSelector() =>
        from typeTokens in Token.EqualTo(FhirPathTokenKind.Identifier)
            .AtLeastOnceDelimitedBy(Token.EqualTo(FhirPathTokenKind.Dot))
        let typeIdentifiers = typeTokens.ToArray()
        from lbrace in Token.EqualTo(FhirPathTokenKind.LeftBrace)
        from elements in (
            // Check for empty initializer {:}
            from colon in Token.EqualTo(FhirPathTokenKind.Colon)
            from rbrace in Token.EqualTo(FhirPathTokenKind.RightBrace)
            select (elements: Array.Empty<ElementAssignmentParseNode>(), isEmpty: true, rbrace)
        ).Or(
            // Parse element assignments. ManyDelimitedBy accepts zero elements, so this
            // also covers the empty object `{}`.
            from assignments in (
                from elementName in Token.EqualTo(FhirPathTokenKind.Identifier)
                    .Or(Token.EqualTo(FhirPathTokenKind.DelimitedIdentifier))
                from colon in Token.EqualTo(FhirPathTokenKind.Colon)
                from valueExpr in Parse.Ref(() => NestedExpression!)
                select new ElementAssignmentParseNode(
                    UnescapeIdentifier(elementName.ToStringValue()),
                    valueExpr,
                    Loc(elementName))
            ).ManyDelimitedBy(Token.EqualTo(FhirPathTokenKind.Comma))
            from rbrace in Token.EqualTo(FhirPathTokenKind.RightBrace)
            select (elements: assignments.ToArray(), isEmpty: false, rbrace)
        )
        // The type name is the last identifier; anything before it is the namespace
        // qualifier (`FHIR.Quantity { ... }`). Unqualified names have no prefix.
        select (ParseNode)new InstanceSelectorParseNode(
            UnescapeIdentifier(typeIdentifiers[^1].ToStringValue()),
            typeIdentifiers.Length > 1
                ? string.Join(".", typeIdentifiers[..^1].Select(t => UnescapeIdentifier(t.ToStringValue())))
                : null,
            elements.elements,
            elements.isEmpty,
            Loc(typeIdentifiers[0], elements.rbrace));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> QualifiedIdentifier =
        from parts in Token.EqualTo(FhirPathTokenKind.Identifier)
            .Or(Token.EqualTo(FhirPathTokenKind.DelimitedIdentifier))
            .AtLeastOnceDelimitedBy(Token.EqualTo(FhirPathTokenKind.Dot))
        select (ParseNode)new IdentifierParseNode(
            string.Join(".", parts.Select(t => UnescapeIdentifier(t.ToStringValue()))),
            Loc(parts.First(), parts.Last()));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> TypeSpecifierArgument =
        QualifiedIdentifier;

    private static bool IsTypeSpecifierFunction(string functionName)
    {
        var unescaped = UnescapeIdentifier(functionName);
        return unescaped.Equals("oftype", StringComparison.OrdinalIgnoreCase) ||
               unescaped.Equals("as", StringComparison.OrdinalIgnoreCase) ||
               unescaped.Equals("is", StringComparison.OrdinalIgnoreCase);
    }

    private static TokenListParser<FhirPathTokenKind, ParseNode> IdentifierOrFunction() =>
        from nameToken in Token.EqualTo(FhirPathTokenKind.Identifier)
            .Or(Token.EqualTo(FhirPathTokenKind.DelimitedIdentifier))
            .Or(Token.EqualTo(FhirPathTokenKind.Contains))
            .Or(Token.EqualTo(FhirPathTokenKind.As))
            .Or(Token.EqualTo(FhirPathTokenKind.Is))
            .Or(Token.EqualTo(FhirPathTokenKind.In))
        from maybeArgs in (
            from lparen in Token.EqualTo(FhirPathTokenKind.LeftParen)
            from args in (IsTypeSpecifierFunction(nameToken.ToStringValue())
                ? TypeSpecifierArgument.ManyDelimitedBy(Token.EqualTo(FhirPathTokenKind.Comma))
                : Parse.Ref(() => NestedExpression!).ManyDelimitedBy(Token.EqualTo(FhirPathTokenKind.Comma)))
            from rparen in Token.EqualTo(FhirPathTokenKind.RightParen)
            select (args, rparen)
        ).Optional()
        select maybeArgs.HasValue
            ? (ParseNode)new FunctionCallParseNode(
                new ScopeParseNode("that", default),
                UnescapeIdentifier(nameToken.ToStringValue()),
                maybeArgs.Value.args.ToArray(),
                Loc(nameToken, maybeArgs.Value.rparen))
            : (ParseNode)new PropertyAccessParseNode(
                null,
                UnescapeIdentifier(nameToken.ToStringValue()),
                Loc(nameToken));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> Term =
        Literal
            .Or(Axis.Select(a => (ParseNode)a))
            .Or(ExternalConstant)
            .Or(ParenthesizedExpression)
            .Or(InstanceSelector().Try()) // Try instance selector before identifier (needs lookahead for '{')
            .Or(EmptyCollection)
            .Or(IdentifierOrFunction());

    private static readonly TokenListParser<FhirPathTokenKind, Func<ParseNode, ParseNode>> DotInvocation =
        from dot in Token.EqualTo(FhirPathTokenKind.Dot)
        from nameToken in Token.EqualTo(FhirPathTokenKind.Identifier)
            .Or(Token.EqualTo(FhirPathTokenKind.DelimitedIdentifier))
            .Or(Token.EqualTo(FhirPathTokenKind.Contains))
            .Or(Token.EqualTo(FhirPathTokenKind.As))
            .Or(Token.EqualTo(FhirPathTokenKind.Is))
            .Or(Token.EqualTo(FhirPathTokenKind.In))
        from maybeFunction in (
            from lparen in Token.EqualTo(FhirPathTokenKind.LeftParen)
            from args in (IsTypeSpecifierFunction(nameToken.ToStringValue())
                ? TypeSpecifierArgument.ManyDelimitedBy(Token.EqualTo(FhirPathTokenKind.Comma))
                : Parse.Ref(() => NestedExpression!).ManyDelimitedBy(Token.EqualTo(FhirPathTokenKind.Comma)))
            from rparen in Token.EqualTo(FhirPathTokenKind.RightParen)
            select (args, rparen)
        ).Optional()
        select new Func<ParseNode, ParseNode>(focus =>
            maybeFunction.HasValue
                ? new FunctionCallParseNode(
                    focus,
                    UnescapeIdentifier(nameToken.ToStringValue()),
                    maybeFunction.Value.args.ToArray(),
                    Loc(nameToken, maybeFunction.Value.rparen))
                : new ChildParseNode(
                    focus,
                    UnescapeIdentifier(nameToken.ToStringValue()),
                    Loc(nameToken)));

    private static readonly TokenListParser<FhirPathTokenKind, Func<ParseNode, ParseNode>> IndexerInvocation =
        from lbracket in Token.EqualTo(FhirPathTokenKind.LeftBracket)
        from index in Parse.Ref(() => NestedExpression!)
        from rbracket in Token.EqualTo(FhirPathTokenKind.RightBracket)
        select new Func<ParseNode, ParseNode>(focus =>
            new IndexerParseNode(focus, index, Loc(lbracket, rbracket)));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> InvocationExpression =
        from initial in Term
        from invocations in DotInvocation.Try().Or(IndexerInvocation.Try()).Many()
        select invocations.Aggregate(initial, (current, invoke) => invoke(current));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> PolarityExpression =
        Token.EqualTo(FhirPathTokenKind.Plus)
            .Or(Token.EqualTo(FhirPathTokenKind.Minus))
            .Optional()
            .Then(op => InvocationExpression.Select(expr =>
                op.HasValue
                    ? (ParseNode)new UnaryParseNode(op.Value.ToStringValue(), expr, Loc(op.Value))
                    : expr));

    private static TokenListParser<FhirPathTokenKind, ParseNode> BinaryOp(
        TokenListParser<FhirPathTokenKind, Token<FhirPathTokenKind>> opParser,
        TokenListParser<FhirPathTokenKind, ParseNode> operandParser) =>
        Parse.Chain(opParser, operandParser, (op, left, right) =>
            new BinaryParseNode(left, op.ToStringValue(), right, Loc(op)));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> MultiplicativeExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.Multiply)
                .Or(Token.EqualTo(FhirPathTokenKind.Divide))
                .Or(Token.EqualTo(FhirPathTokenKind.Div))
                .Or(Token.EqualTo(FhirPathTokenKind.Mod)),
            PolarityExpression);

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> AdditiveExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.Plus)
                .Or(Token.EqualTo(FhirPathTokenKind.Minus))
                .Or(Token.EqualTo(FhirPathTokenKind.Ampersand)),
            MultiplicativeExpression);

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> UnionExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.Union),
            AdditiveExpression);

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> InequalityExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.LessThan)
                .Or(Token.EqualTo(FhirPathTokenKind.LessThanOrEqual))
                .Or(Token.EqualTo(FhirPathTokenKind.GreaterThan))
                .Or(Token.EqualTo(FhirPathTokenKind.GreaterThanOrEqual)),
            UnionExpression);

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> TypeExpression =
        InequalityExpression.Then(left =>
            Token.EqualTo(FhirPathTokenKind.Is)
                .Or(Token.EqualTo(FhirPathTokenKind.As))
                .Then(op => TypeSpecifierArgument.Select(typeName => (op, typeName)))
                .Optional()
                .Select(typeOp =>
                    typeOp.HasValue
                        ? (ParseNode)new BinaryParseNode(
                            left,
                            typeOp.Value.op.ToStringValue(),
                            typeOp.Value.typeName,
                            Loc(typeOp.Value.op))
                        : left));

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> EqualityExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.Equals)
                .Or(Token.EqualTo(FhirPathTokenKind.NotEquals))
                .Or(Token.EqualTo(FhirPathTokenKind.Equivalent))
                .Or(Token.EqualTo(FhirPathTokenKind.NotEquivalent)),
            TypeExpression);

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> MembershipExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.In)
                .Or(Token.EqualTo(FhirPathTokenKind.Contains)),
            EqualityExpression);

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> AndExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.And),
            MembershipExpression);

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> OrExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.Or)
                .Or(Token.EqualTo(FhirPathTokenKind.Xor)),
            AndExpression);

    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> ImpliesExpression =
        BinaryOp(
            Token.EqualTo(FhirPathTokenKind.Implies),
            OrExpression);

    public static readonly TokenListParser<FhirPathTokenKind, ParseNode> Expression = ImpliesExpression;

    // Every bracket level - parentheses, function arguments, indexers, instance-selector values - re-enters
    // the grammar through this parser, and each re-entry descends through every precedence level above, so
    // this is where the parser's stack use grows. Checking here bounds the unchecked recursion between two
    // checks to a single bracket level. FhirPathParser turns the exception into a FormatException.
    private static readonly TokenListParser<FhirPathTokenKind, ParseNode> NestedExpression = input =>
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        return Expression(input);
    };

    /// <summary>
    /// Converts a numeric literal, failing the parse when it does not fit the target type. FHIRPath
    /// Integer is 32-bit, so an out-of-range literal is a malformed expression rather than an evaluation
    /// result. Superpower does not intercept callback exceptions, so this surfaces from
    /// <c>FhirPathParser.Parse</c> as the documented <see cref="FormatException"/>.
    /// </summary>
    private static T ParseNumber<T>(string text, string kind, Token<FhirPathTokenKind> token, NumberStyles styles)
        where T : INumber<T>
    {
        if (T.TryParse(text, styles, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        throw new FormatException(
            $"The {kind} literal '{text}' at position {token.Position.Absolute} is outside the range of {typeof(T).Name}.");
    }

    private static string UnescapeString(string str)
    {
        // Remove quotes if present
        if (str.StartsWith("'", StringComparison.Ordinal) && str.EndsWith("'", StringComparison.Ordinal) && str.Length >= 2)
        {
            str = str.Substring(1, str.Length - 2);
        }

        // Handle SQL-style escaping first (for backward compatibility)
        str = str.Replace("''", "'", StringComparison.Ordinal);

        // Handle backslash escapes
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < str.Length; )
        {
            if (str[i] == '\\' && i + 1 < str.Length)
            {
                char next = str[i + 1];
                switch (next)
                {
                    case '\'':
                        sb.Append('\'');
                        i += 2; // Skip both \ and '
                        break;
                    case '"':
                        sb.Append('"');
                        i += 2; // Skip both \ and "
                        break;
                    case '`':
                        sb.Append('`');
                        i += 2; // Skip both \ and `
                        break;
                    case '/':
                        sb.Append('/');
                        i += 2; // Skip both \ and /
                        break;
                    case '\\':
                        sb.Append('\\');
                        i += 2; // Skip both backslashes
                        break;
                    case 'r':
                        sb.Append('\r');
                        i += 2; // Skip \ and r
                        break;
                    case 'n':
                        sb.Append('\n');
                        i += 2; // Skip \ and n
                        break;
                    case 't':
                        sb.Append('\t');
                        i += 2; // Skip \ and t
                        break;
                    case 'f':
                        sb.Append('\f');
                        i += 2; // Skip \ and f
                        break;
                    case 'u':
                        if (i + 5 < str.Length)
                        {
                            var hex = str.Substring(i + 2, 4);
                            if (int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int codeUnit))
                            {
                                i += 6; // Skip \, u, and 4 hex digits
                                i += AppendUnicodeEscape(sb, (char)codeUnit, str, i);
                            }
                            else
                            {
                                sb.Append(str[i]); // Invalid hex, keep backslash
                                i++;
                            }
                        }
                        else
                        {
                            sb.Append(str[i]); // Incomplete escape, keep backslash
                            i++;
                        }
                        break;
                    default:
                        sb.Append(str[i]); // Unknown escape, keep backslash
                        i++;
                        break;
                }
            }
            else
            {
                sb.Append(str[i]);
                i++;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Appends the character a <c>\uXXXX</c> escape denotes. A high surrogate must be completed by an
    /// immediately following low-surrogate escape (the JSON spelling of a non-BMP code point); a surrogate
    /// outside such a pair is not a character and is rejected.
    /// </summary>
    /// <returns>The number of characters after the first escape that were consumed.</returns>
    private static int AppendUnicodeEscape(System.Text.StringBuilder sb, char codeUnit, string str, int next)
    {
        if (!char.IsSurrogate(codeUnit))
        {
            sb.Append(codeUnit);
            return 0;
        }

        if (char.IsHighSurrogate(codeUnit) && TryReadLowSurrogateEscape(str, next, out var low))
        {
            sb.Append(codeUnit).Append(low);
            return 6;
        }

        throw new FormatException(
            $"The escape '\\u{(int)codeUnit:X4}' is a surrogate that is not part of a valid pair; "
            + "write a non-BMP character as a high surrogate escape followed by a low surrogate escape.");
    }

    private static bool TryReadLowSurrogateEscape(string str, int index, out char low)
    {
        low = default;
        if (index + 5 >= str.Length || str[index] != '\\' || str[index + 1] != 'u')
        {
            return false;
        }

        if (!int.TryParse(str.AsSpan(index + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            || !char.IsLowSurrogate((char)value))
        {
            return false;
        }

        low = (char)value;
        return true;
    }

    private static string UnescapeIdentifier(string id)
    {
        if ((id.StartsWith("`", StringComparison.Ordinal) && id.EndsWith("`", StringComparison.Ordinal)) ||
            (id.StartsWith("\"", StringComparison.Ordinal) && id.EndsWith("\"", StringComparison.Ordinal)))
        {
            return id.Substring(1, id.Length - 2);
        }
        return id;
    }
}
