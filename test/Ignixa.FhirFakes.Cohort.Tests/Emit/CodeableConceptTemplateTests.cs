// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Emit;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Emit;

public class CodeableConceptTemplateTests
{
    private const string StandardSystem = "http://loinc.org";
    private const string Local = "http://example.org/CodeSystem/local";

    [Theory]
    [InlineData((int)CodeForm.Standard, """{"coding":[{"system":"http://loinc.org","code":"718-7","display":"Hemoglobin \"Hb\""}]}""")]
    [InlineData((int)CodeForm.LocalSystem, """{"coding":[{"system":"http://example.org/CodeSystem/local","code":"718-7","display":"Hemoglobin \"Hb\""}]}""")]
    [InlineData((int)CodeForm.TextOnly, """{"text":"Hemoglobin \"Hb\""}""")]
    public void GivenForm_WhenWritten_ThenElementValue(int form, string expected) =>
        Write(new CodeableConceptTemplate(StandardSystem, Local), (CodeForm)form).ShouldBe(expected);

    [Fact]
    public void GivenNoLocalSystem_WhenLocalFormWritten_ThenThrows() =>
        Should.Throw<ArgumentException>(() => Write(new CodeableConceptTemplate(StandardSystem, localSystem: null), CodeForm.LocalSystem));

    [Fact]
    public void GivenEmptyCode_WhenSized_ThenThrows() =>
        Should.Throw<ArgumentException>(() => new CodeableConceptTemplate(StandardSystem, Local).MaxLength(string.Empty, "x", system: null));

    [Theory]
    [InlineData((int)CodeForm.Standard, """{"coding":[{"system":"http://example.org/fhir/CodeSystem/local-\"a\"","code":"718-7","display":"Hemoglobin \"Hb\""}]}""")]
    [InlineData((int)CodeForm.LocalSystem, """{"coding":[{"system":"http://example.org/CodeSystem/local","code":"718-7","display":"Hemoglobin \"Hb\""}]}""")]
    [InlineData((int)CodeForm.TextOnly, """{"text":"Hemoglobin \"Hb\""}""")]
    public void GivenAnEntrySystem_WhenWritten_ThenTheStandardFormIsInItAndTheOtherFormsAreUnchanged(int form, string expected) =>
        Write(new CodeableConceptTemplate(StandardSystem, Local), (CodeForm)form, "http://example.org/fhir/CodeSystem/local-\"a\"").ShouldBe(expected);

    [Fact]
    public void GivenAnEmptyEntrySystem_WhenSized_ThenThrows() =>
        Should.Throw<ArgumentException>(() => new CodeableConceptTemplate(StandardSystem, Local).MaxLength("718-7", "x", string.Empty));

    [Theory]
    [InlineData(true, false, (int)CodeForm.Standard, """{"coding":[{"system":"http://loinc.org","code":"718-7","display":"Hemoglobin \"Hb\""}]}""")]
    [InlineData(false, false, (int)CodeForm.Standard, """{"coding":[{"system":"http://loinc.org","code":"718-7"}]}""")]
    [InlineData(false, true, (int)CodeForm.Standard, """{"coding":[{"system":"http://loinc.org","code":"718-7"}],"text":"Hemoglobin \"Hb\""}""")]
    [InlineData(true, true, (int)CodeForm.Standard, """{"coding":[{"system":"http://loinc.org","code":"718-7","display":"Hemoglobin \"Hb\""}],"text":"Hemoglobin \"Hb\""}""")]
    [InlineData(false, true, (int)CodeForm.LocalSystem, """{"coding":[{"system":"http://example.org/CodeSystem/local","code":"718-7"}],"text":"Hemoglobin \"Hb\""}""")]
    [InlineData(false, false, (int)CodeForm.TextOnly, """{"text":"Hemoglobin \"Hb\""}""")]
    [InlineData(true, true, (int)CodeForm.TextOnly, """{"text":"Hemoglobin \"Hb\""}""")]
    public void GivenCodingShape_WhenWritten_ThenDisplayAndTextFollowIt(bool display, bool text, int form, string expected) =>
        Write(new CodeableConceptTemplate(StandardSystem, Local, display, text), (CodeForm)form).ShouldBe(expected);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void GivenNoCode_WhenWritten_ThenTextOnly(bool display, bool text)
    {
        // Arrange
        var template = new CodeableConceptTemplate(StandardSystem, Local, display, text);
        var buffer = new byte[template.MaxLength(code: null, "a & b", system: null)];
        int position = 0;

        // Act
        template.Write(CodeForm.Standard, code: null, "a & b", system: null, buffer, ref position);

        // Assert
        Encoding.UTF8.GetString(buffer, 0, position).ShouldBe("""{"text":"a & b"}""");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void GivenWorstCaseStrings_WhenSizedAndWrittenInEveryForm_ThenTheSizeCoversTheBytes(bool display, bool text)
    {
        // Arrange
        string worst = new('\u0001', 9);
        var template = new CodeableConceptTemplate(StandardSystem, Local, display, text);

        // Act / Assert
        foreach (CodeForm form in Enum.GetValues<CodeForm>())
        {
            foreach (string? system in new[] { null, worst })
            {
                var buffer = new byte[template.MaxLength(worst, worst, system)];
                int position = 0;
                template.Write(form, worst, worst, system, buffer, ref position);
                position.ShouldBeLessThanOrEqualTo(buffer.Length);
            }
        }
    }

    private static string Write(CodeableConceptTemplate template, CodeForm form, string? system = null)
    {
        const string Code = "718-7";
        const string Display = "Hemoglobin \"Hb\"";
        var buffer = new byte[template.MaxLength(Code, Display, system)];
        int position = 0;
        template.Write(form, Code, Display, system, buffer, ref position);
        return Encoding.UTF8.GetString(buffer, 0, position);
    }
}
