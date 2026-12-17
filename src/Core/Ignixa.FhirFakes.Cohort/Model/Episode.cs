// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A clinical event an <see cref="Overlay"/> forces on the patients it selects, in every stay that has its anchor: a
/// hospital condition recorded at the anchor on the stay's hospital encounter, and lab trajectories after it.
/// </summary>
/// <param name="OverlayName">The overlay the episode belongs to; part of its resources' local keys.</param>
/// <param name="Index">The episode's position in its overlay; part of its resources' local keys.</param>
/// <param name="At">The anchor.</param>
/// <param name="Condition">The ICD-10-CM code of the condition (with its dot, as <c>items.diagnosis</c> keys it).</param>
/// <param name="Display">The condition's display; when null, the code's <c>items.diagnosis</c> display, which must then exist.</param>
/// <param name="Labs">The lab items modulated after the anchor.</param>
internal sealed record Episode(string OverlayName, int Index, EpisodeAnchor At, string Condition, string? Display, IReadOnlyList<EpisodeLab> Labs)
{
    private static readonly string[] EpisodeKeys = ["at", "condition", "display", "labs"];
    private static readonly string[] LabKeys = ["item", "trajectory", "peakRatio"];

    private static readonly (string Name, EpisodeAnchor Value)[] Anchors =
    [
        ("admit", EpisodeAnchor.Admit),
        ("ed.arrival", EpisodeAnchor.EdArrival),
        ("icu.start", EpisodeAnchor.IcuStart),
    ];

    private static readonly (string Name, LabTrajectory Value)[] Trajectories =
    [
        ("rise-then-plateau", LabTrajectory.RiseThenPlateau),
        ("rise-then-fall", LabTrajectory.RiseThenFall),
        ("fall-then-recover", LabTrajectory.FallThenRecover),
    ];

    /// <summary>The anchor instant in <paramref name="stay"/>, or null when the stay has no such instant (no episode there).</summary>
    public long? AnchorEpoch(StaySkeleton stay) => At switch
    {
        EpisodeAnchor.Admit => stay.AdmitEpoch,
        EpisodeAnchor.EdArrival => stay.EdArrivalEpoch,
        EpisodeAnchor.IcuStart => stay.IcuStartEpoch,
        _ => throw new InvalidOperationException($"Unknown episode anchor {At}."),
    };

    /// <summary>
    /// The local key of the episode's condition in stay <paramref name="stayOrdinal"/>: disjoint from every provider's keys
    /// and named by overlay and episode, so adding an episode or another overlay never moves an existing resource.
    /// </summary>
    public string ConditionKey(int stayOrdinal) =>
        string.Create(CultureInfo.InvariantCulture, $"stay:{stayOrdinal}:episode:{OverlayName}:{Index}");

    /// <summary>Reads episode <paramref name="index"/> of overlay <paramref name="overlayName"/>; null when invalid.</summary>
    internal static Episode? Read(string overlayName, int index, JsonNode? node, string path, List<ModelError> errors)
    {
        int before = errors.Count;
        if (OverlayJson.Object(node, path, EpisodeKeys, errors) is not { } episode)
        {
            return null;
        }

        EpisodeAnchor? at = Choice(episode, "at", path, Anchors, errors);
        string? condition = OverlayJson.Required(episode, "condition", path, errors) is { } conditionNode
            ? OverlayJson.String(conditionNode, ModelPath.Property(path, "condition"), errors)
            : null;
        string? display = episode.TryGetPropertyValue("display", out JsonNode? displayNode)
            ? OverlayJson.String(displayNode, ModelPath.Property(path, "display"), errors)
            : null;

        List<EpisodeLab> labs = [];
        if (episode.TryGetPropertyValue("labs", out JsonNode? labsNode))
        {
            string labsPath = ModelPath.Property(path, "labs");
            if (labsNode is not JsonArray array)
            {
                errors.Add(new ModelError(labsPath, "must be an array."));
            }
            else
            {
                for (int i = 0; i < array.Count; i++)
                {
                    if (ReadLab(array[i], ModelPath.Index(labsPath, i), errors) is { } lab)
                    {
                        labs.Add(lab);
                    }
                }
            }
        }

        return errors.Count > before ? null : new Episode(overlayName, index, at!.Value, condition!, display, labs);
    }

    private static EpisodeLab? ReadLab(JsonNode? node, string path, List<ModelError> errors)
    {
        int before = errors.Count;
        if (OverlayJson.Object(node, path, LabKeys, errors) is not { } lab)
        {
            return null;
        }

        string? item = OverlayJson.Required(lab, "item", path, errors) is { } itemNode ? OverlayJson.String(itemNode, ModelPath.Property(path, "item"), errors) : null;
        LabTrajectory? trajectory = Choice(lab, "trajectory", path, Trajectories, errors);
        string ratioPath = ModelPath.Property(path, "peakRatio");
        double? peakRatio = OverlayJson.Required(lab, "peakRatio", path, errors) is { } ratioNode ? OverlayJson.Number(ratioNode, ratioPath, errors) : null;
        if (peakRatio is { } ratio)
        {
            if (ratio <= 0)
            {
                errors.Add(new ModelError(ratioPath, "must be greater than 0."));
            }
            else if (trajectory is LabTrajectory.FallThenRecover && ratio > 1)
            {
                errors.Add(new ModelError(ratioPath, "must not exceed 1 for fall-then-recover, whose ratio is the trough."));
            }
            else if (trajectory is (LabTrajectory.RiseThenPlateau or LabTrajectory.RiseThenFall) && ratio < 1)
            {
                errors.Add(new ModelError(ratioPath, "must be at least 1 for a rising trajectory; use fall-then-recover for a fall."));
            }
        }

        return errors.Count > before ? null : new EpisodeLab(item!, trajectory!.Value, peakRatio!.Value);
    }

    private static T? Choice<T>(JsonObject parent, string name, string path, (string Name, T Value)[] choices, List<ModelError> errors)
        where T : struct
    {
        string memberPath = ModelPath.Property(path, name);
        if (OverlayJson.Required(parent, name, path, errors) is not { } node || OverlayJson.String(node, memberPath, errors) is not { } text)
        {
            return null;
        }

        foreach ((string choice, T value) in choices)
        {
            if (string.Equals(choice, text, StringComparison.Ordinal))
            {
                return value;
            }
        }

        errors.Add(new ModelError(memberPath, $"'{text}' is not one of: {string.Join(", ", choices.Select(choice => choice.Name))}."));
        return null;
    }

}
