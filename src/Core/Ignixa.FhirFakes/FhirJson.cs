// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes;

/// <summary>
/// Writes single-coding FHIR <c>Coding</c> and <c>CodeableConcept</c> JSON. Properties appear in the order system, code,
/// display (Coding) and coding, text (CodeableConcept); a null display or text is omitted. A concept can also wrap a
/// coding its caller built, for codings whose properties are optional or ordered differently.
/// </summary>
internal static class FhirJson
{
    public static JsonObject Coding(FhirCode code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Coding(code.System, code.Code, code.Display);
    }

    public static JsonObject Coding(string system, string code, string? display = null)
    {
        var coding = new JsonObject
        {
            ["system"] = system,
            ["code"] = code,
        };

        if (display is not null)
        {
            coding["display"] = display;
        }

        return coding;
    }

    public static JsonObject CodeableConcept(FhirCode code, string? text = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        return CodeableConcept(Coding(code), text);
    }

    public static JsonObject CodeableConcept(string system, string code, string? display = null, string? text = null) =>
        CodeableConcept(Coding(system, code, display), text);

    public static JsonObject CodeableConcept(JsonObject coding, string? text = null)
    {
        var concept = new JsonObject
        {
            ["coding"] = new JsonArray { coding },
        };

        if (text is not null)
        {
            concept["text"] = text;
        }

        return concept;
    }
}
