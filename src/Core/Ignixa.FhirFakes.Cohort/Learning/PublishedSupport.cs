// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// The support of a learned layer as it may leave the learner. The exact counts a verifier sizes its checks by include or
/// border on the small groups suppression withholds: a total less what was written gives a suppressed group's size, a count
/// of odd records may be one patient's, a stay count per LOS bin may be a single stay's. So of the numbers only these are
/// kept: <c>patients</c>, everywhere rounded down to a multiple of <c>minPatientsPerCell</c>, which leaves any difference of
/// two of them uncertain by more than a suppressed group; <c>suppressedCells</c>; the learner's own settings; and shares of
/// written cells. Whatever else is a number is left out, so a count added later is withheld until it is listed here.
/// </summary>
internal static class PublishedSupport
{
    // Numbers that are settings of the learner, or say only how many cells were withheld.
    private static readonly string[] Published = ["minPatientsPerCell", SectionSupport.SuppressedCellsProperty, "sampleCapacity", "valueBudget"];

    // Members holding shares over whitelisted units and shrinkage factors, which rest on written cells alone.
    private static readonly string[] Shares = ["units", "shrunk"];

    /// <summary>A copy of <paramref name="layer"/>, a learned layer with exact support, whose support is publishable.</summary>
    public static JsonObject Of(JsonObject layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        var published = (JsonObject)layer.DeepClone();
        JsonObject support = published[SectionSupport.SupportProperty]!.AsObject();
        published[SectionSupport.SupportProperty] = Publishable(support, (long)support["minPatientsPerCell"]!);
        return published;
    }

    /// <summary>Whether a support number named <paramref name="name"/> is left out of a published layer.</summary>
    public static bool IsWithheld(string name) => name != SectionSupport.PatientsProperty && !Published.Contains(name, StringComparer.Ordinal);

    private static JsonObject Publishable(JsonObject support, long minPatients)
    {
        var published = new JsonObject();
        foreach ((string name, JsonNode? value) in support)
        {
            JsonNode? kept = value switch
            {
                JsonObject members when !Shares.Contains(name, StringComparer.Ordinal) => Publishable(members, minPatients),
                JsonValue number when number.GetValueKind() == JsonValueKind.Number => Publishable(name, number, minPatients),
                _ => value?.DeepClone(),
            };

            // An object of withheld counts alone goes with them; cells stays, if only to say that none was written.
            if (kept is not null and not JsonObject { Count: 0 } || name == CellSupport.Property)
            {
                published[name] = kept;
            }
        }

        return published;
    }

    // Parsed, so callers get plain JSON numbers as in the rest of the layer.
    private static JsonNode? Publishable(string name, JsonValue number, long minPatients) =>
        name == SectionSupport.PatientsProperty ? JsonNode.Parse(((long)number / minPatients * minPatients).ToString(CultureInfo.InvariantCulture))
        : IsWithheld(name) ? null
        : number.DeepClone();
}
