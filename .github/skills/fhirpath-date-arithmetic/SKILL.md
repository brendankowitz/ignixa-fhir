---
name: fhirpath-date-arithmetic
description: Checks that FHIRPath date/time arithmetic (@2024-01-31 + 1 month, Patient.birthDate + 18 years, @T10 - 1 hour) gives the specification's answer, by evaluating every sum in a bound with the real parser and interpreter. Use when changing EvaluateDateTimeArithmetic, ConvertQuantityToPrecision, AddAtPrecision, TryParsePartialDateTime, FormatDateTimeWithPrecision or the date/time unit tables in FhirPathEvaluator, GetLiteralPrecision in FhirTemporal, CalendarDuration, or the date, dateTime and time literals in FhirPathTokenizer, or when a FHIRPath date sum is empty or off by one.
---

# FHIRPath date/time arithmetic

**Property.** For every date, dateTime or time in the bound, adding or subtracting a time-valued quantity gives a value
the FHIRPath specification allows, at the precision of the left operand.

**Harm.** Invariants, search parameter expressions and views compute due dates and ages this way. A wrong or empty sum
gives a wrong answer with no error.

`run.cs` evaluates 1,252,656 expressions with `FhirPathParser` and `FhirPathEvaluator`. There is no model: the code under
test is the product. No verifier runs on C#, so the inputs are generated exhaustively within the bound. The expected
answers come from `verifier/Oracle.cs` and `verifier/Civil.cs`, written from the specification with whole numbers only.
They do not use `DateTime`, `double` or any Ignixa helper.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` (see `../SkillHost/README.md`):

```shell
dotnet run .github/skills/fhirpath-date-arithmetic/run.cs
```

It needs only the .NET SDK and takes about 90 seconds.

| Exit | Meaning |
|---|---|
| 0 | No violation. |
| 1 | Exactly the violations in `known-findings.txt`. This is the expected result at the sync commit. |
| 3 | A `NEW` violation, or a known one whose count `CHANGED`. |
| 2 | Something did not run, so there is no answer. |

A `GONE` line means a known finding no longer happens. If you fixed it on purpose, delete its line from
`known-findings.txt`. If you fixed part of one, its count goes down: check that, then record the new count.

## What it finds at the sync commit

Four causes account for all 69,827 violations. Each was observed on the product.

| Finding | Smallest example | Product gives | Specification gives | Cause in `FhirPathEvaluator` |
|---|---|---|---|---|
| `fraction-loses-millisecond` | `@T00:00:00.000 + 1.001 seconds` | `00:00:01.000` | `00:00:01.001` | `AddAtPrecision` computes `amount * 1000` in `double`, gets 1000.999…, and the output format drops the rest. |
| `part-second-subtracts-whole-second` | `@T10:00:00 - 1 millisecond` | `09:59:59` | `10:00:00` | `ConvertQuantityToPrecision` keeps the fraction at second precision, and the output format then rounds down. |
| `hour-literal-gives-empty` | `@T10 + 1 hour` | empty | `11` | `TryParseFhirDateTime` uses `DateTimeOffset.TryParse`, which refuses a time with only an hour. |
| `trailing-T-literal-gives-empty` | `@2014T + 1 year` | empty | `2015` | `EvaluateDateTimeArithmetic` keeps the trailing `T` that marks a partial dateTime, so the year, month or day does not parse. |

- The first affects 372 of the 60,000 amounts from 0.000 to 59.999 seconds, for additions only.
- The second also happens to values read from resources, for example a `deceasedDateTime` without milliseconds.
- The last two need a literal. FHIR data cannot hold those forms, and `Patient.birthDate` or a partial `deceasedDateTime`
  is right everywhere in the bound.

## What the bound covers

- **486 operands.** Date, dateTime and time at every precision from year to millisecond. Ten days: month ends, leap and
  non-leap February (2000, 1900, 2023, 2024, 2100), year end, and the first and last supported day. Three times: midnight,
  12:30:30.500 and 23:59:59.999. DateTimes have no zone, `+00:00` or `-05:00`.
- **Two ways in.** `@` literals, and `Patient.birthDate`, `Patient.deceased` and `Observation.value` from parsed R4 JSON.
- **515,160 `calendar` sums.** Every operand, `+` and `-`, all eight calendar units, and 59 to 68 amounts per unit around
  the conversion boundaries (12, 24, 30, 60, 365, 1000, 1440, 3600, 86400), including fractions such as 0.999 and 364.999.
- **720,000 `fraction` sums.** Every thousandth of a second from 0.000 to 59.999, `+` and `-`, on six literals with
  milliseconds.
- **15,552 `spelling` sums.** Plural units, the UCUM units the specification allows, and `'a'` and `'mo'`, which must fail.
- **1,944 `empty` sums.** Either side is `{}`.

## Where the specification leaves room

The rules are from "Date/Time Arithmetic" in HL7/FHIRPath `input/pages/index.md` at commit
`0e05192d78266c6f4cf1dee7bd27414cf8143133` (version 3.0). Every rule in `Oracle.cs` quotes its sentence.

- **A part of a second on a value without milliseconds.** The text says to truncate the quantity to the value's precision.
  It elsewhere treats seconds and milliseconds as one precision. The check accepts the truncated quantity and the exact
  sum with milliseconds. The product gives neither when it subtracts.
- **A result before year 1 or after 9999.** The unit table says error, the Math section says empty. Both are accepted.
- **`'wk'`, `'d'`, `'h'` and `'min'`.** Version 2.0.0 (N1) refuses them, 3.0 allows them. The product follows 3.0, and so
  does the check.
- **Fractional weeks.** The fraction is dropped before multiplying by 7. If the product changes to 1.5 weeks = 10 days,
  that is arguable, not clearly wrong.

## Read a violation

Each line gives the expression, the product's answer and the allowed answers. Work out the sum by hand from the
specification's rules first.

- If the hand result is an allowed answer, the product is wrong. Report it; do not change the oracle.
- If the hand result is the product's answer, `Oracle.cs` is wrong. Correct the rule and quote the sentence.
- If the class name is one of the four findings, compare with the table above. `Finding.cs` matches a finding only on its
  exact wrong answer, so any other wrong answer is printed as `NEW`.

## Prove it can fail

`mutate.cs` works on a scratch copy, never on the checkout, and takes about 11 minutes. Pass names to run only some.

| Patch | Change | Result |
|---|---|---|
| `year-is-360-days` | Days convert to years at 360 | Caught: `@0001 + 52 week` gives `0002` |
| `keep-fraction-of-hour` | Fractions of hours and minutes are applied | Caught: `@0001-01-01T00:00 + 0.5 hour` gives `00:30` |
| `week-is-five-days` | A week adds 5 days | Caught: `@0001-01-01 + 1 week` gives `0001-01-06` |
| `month-is-30-days` | A month adds 30 days | Caught: `@0001-01 + 1 month` gives `0001-01` |
| `drop-fraction-of-second` | Fractions of a second are ignored | Caught: `+ 0.002 seconds` changes nothing |
| `ignore-unsupported-unit` | `@2024-01-01 + 1 hour` gives empty, not an error | Caught: gives empty where an error is required |
| `diagnostics/resolve-all-findings` | Removes the four causes above | Passes, exit 0 |

The last one shows that the four causes are the only ones, and that the check can pass. It is a diagnostic, not a
reviewed fix.

## Keep it in step

Sync commit: `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`.

| Covered code | What the check relies on |
|---|---|
| `src/Core/Ignixa.FhirPath/Evaluation/FhirPathEvaluator.cs` | `EvaluateAddition` and `EvaluateSubtraction` for date/time operands, `EvaluateDateTimeArithmetic`, `ConvertQuantityToPrecision`, `DropIgnoredFraction`, `AddAtPrecision`, `TryParsePartialDateTime`, `TryParseFhirDateTime`, `FormatDateTimeWithPrecision`, `GetDateTimeArithmeticUnitPrecision`, `ThrowIfUnsupportedUnit`, `ThrowIfCalendarIncompatibleUnit` |
| `src/Core/Ignixa.Abstractions/Structure/FhirTemporal.cs` | `GetLiteralPrecision`, `GetLowerBound` |
| `src/Core/Ignixa.FhirPath/Parser/FhirPathTokenizer.cs` | Date, dateTime, time and quantity literals |
| `src/Core/Ignixa.FhirPath/Types/CalendarDuration.cs` | Unit spellings |

```shell
git diff c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0 -- src/Core/Ignixa.FhirPath src/Core/Ignixa.Abstractions/Structure/FhirTemporal.cs
```

If a change is intended, update `Oracle.cs` from the specification text, then `Bound.cs` if a new unit, precision or
literal form exists, then rerun `run.cs` and `mutate.cs`. A patch that no longer applies makes `mutate.cs` exit 2: remake
it against the new code. Move the sync commit forward only after you confirm that this file describes the code there.

## Not covered

- Compiled expressions. `FhirPathDelegateCompiler` does not compile arithmetic and falls back to the interpreter, so there
  is no second implementation to compare.
- Comparing dates, `now()`, `today()`, date differences, and `instant` values.
- Fractions finer than a millisecond, the `fraction` sums on resource values, zones other than the two above, and zones in
  the years 1 and 9999.
- STU3, R4B and R5 resource models. The arithmetic code does not depend on the version.
