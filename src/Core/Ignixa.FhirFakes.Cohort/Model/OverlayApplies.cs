// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Which patients an <see cref="Overlay"/> applies to: those whose skeleton (always sampled from the base model) meets
/// every given <c>when</c> predicate, thinned to <see cref="Fraction"/> of them by a stateless hash draw
/// (<see cref="Operations.OverlaySelector"/>). The predicate set is closed: <c>encounter.hasIcu</c> and
/// <c>encounter.hasEd</c> (some stay has an ICU stay / arrives through the ED, or none does when false), <c>age.min</c> and
/// <c>age.max</c> (completed years at the first stay's admission, both inclusive) and <c>losBin</c> (some stay falls in that
/// <c>topology.losBins</c> bin). An absent predicate always holds.
/// </summary>
internal sealed record OverlayApplies(double Fraction, bool? HasIcu, bool? HasEd, int? AgeMin, int? AgeMax, string? LosBin)
{
    public const string HasIcuKey = "encounter.hasIcu";
    public const string HasEdKey = "encounter.hasEd";
    public const string AgeMinKey = "age.min";
    public const string AgeMaxKey = "age.max";
    public const string LosBinKey = "losBin";

    private const int MaxAge = 150;

    private static readonly string[] AppliesKeys = ["fraction", "when"];
    private static readonly string[] WhenKeys = [HasIcuKey, HasEdKey, AgeMinKey, AgeMaxKey, LosBinKey];

    /// <summary>Whether <paramref name="skeleton"/> meets every predicate given; the fraction is not considered.</summary>
    public bool Matches(PatientSkeleton skeleton)
    {
        if (HasIcu is { } hasIcu && skeleton.Stays.Any(stay => stay.IcuStartEpoch is not null) != hasIcu)
        {
            return false;
        }

        if (HasEd is { } hasEd && skeleton.Stays.Any(stay => stay.EdArrivalEpoch is not null) != hasEd)
        {
            return false;
        }

        if (AgeMin is not null || AgeMax is not null)
        {
            int age = CompletedYears(skeleton.BirthEpoch, skeleton.Stays[0].AdmitEpoch);
            if (age < AgeMin || age > AgeMax)
            {
                return false;
            }
        }

        return LosBin is not { } bin || skeleton.Stays.Any(stay => string.Equals(stay.LosBin, bin, StringComparison.Ordinal));
    }

    /// <summary>Reads <c>applies</c> at <paramref name="path"/>, recording every problem to <paramref name="errors"/>; null when invalid.</summary>
    internal static OverlayApplies? Read(JsonNode? node, string path, List<ModelError> errors)
    {
        int before = errors.Count;
        if (OverlayJson.Object(node, path, AppliesKeys, errors) is not { } applies)
        {
            return null;
        }

        string fractionPath = ModelPath.Property(path, "fraction");
        double? fraction = OverlayJson.Required(applies, "fraction", path, errors) is { } fractionNode
            ? OverlayJson.Number(fractionNode, fractionPath, errors)
            : null;
        if (fraction is < 0 or > 1)
        {
            errors.Add(new ModelError(fractionPath, "must be in [0, 1]."));
        }

        bool? hasIcu = null;
        bool? hasEd = null;
        int? ageMin = null;
        int? ageMax = null;
        string? losBin = null;
        if (applies.TryGetPropertyValue("when", out JsonNode? whenNode))
        {
            string whenPath = ModelPath.Property(path, "when");
            if (OverlayJson.Object(whenNode, whenPath, WhenKeys, errors) is { } when)
            {
                foreach ((string key, JsonNode? value) in when)
                {
                    string keyPath = ModelPath.Property(whenPath, key);
                    switch (key)
                    {
                        case HasIcuKey:
                            hasIcu = OverlayJson.Boolean(value, keyPath, errors);
                            break;
                        case HasEdKey:
                            hasEd = OverlayJson.Boolean(value, keyPath, errors);
                            break;
                        case AgeMinKey:
                            ageMin = OverlayJson.Integer(value, keyPath, 0, MaxAge, errors);
                            break;
                        case AgeMaxKey:
                            ageMax = OverlayJson.Integer(value, keyPath, 0, MaxAge, errors);
                            break;
                        case LosBinKey:
                            losBin = OverlayJson.String(value, keyPath, errors);
                            break;
                    }
                }

                if (ageMax < ageMin)
                {
                    errors.Add(new ModelError(ModelPath.Property(whenPath, AgeMaxKey), $"must not be below {AgeMinKey} ({ageMin})."));
                }
            }
        }

        return errors.Count > before ? null : new OverlayApplies(fraction!.Value, hasIcu, hasEd, ageMin, ageMax, losBin);
    }


    // Whole years from birth to the instant, by UTC calendar date: a birthday counts from its own date.
    private static int CompletedYears(long birthEpoch, long atEpoch)
    {
        (long birthYear, int birthMonth, int birthDay) = CivilCalendar.CivilFromDays(CivilCalendar.SplitEpochSeconds(birthEpoch).Day);
        (long year, int month, int day) = CivilCalendar.CivilFromDays(CivilCalendar.SplitEpochSeconds(atEpoch).Day);
        long years = year - birthYear - ((month, day).CompareTo((birthMonth, birthDay)) < 0 ? 1 : 0);
        return (int)Math.Clamp(years, int.MinValue, int.MaxValue);
    }
}
