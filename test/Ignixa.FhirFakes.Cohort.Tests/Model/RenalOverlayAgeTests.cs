// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>
/// The shipped <c>older-adult-renal</c> overlay selects by age at the first admission (<c>age.min</c> 75, in completed years
/// by UTC calendar date), never at a later stay: at fraction 1, a patient admitted first the day before turning 75 is not
/// selected even when a later stay comes after the birthday, and one admitted first on the birthday is.
/// </summary>
public class RenalOverlayAgeTests
{
    private const ulong Seed = 42;
    private const string Bin = "short";

    private static readonly long Birth = Epoch(1950, 6, 15, 12);
    private static readonly long LastSecondBeforeBirthday = Epoch(2025, 6, 14, 23, 59, 59);
    private static readonly long Birthday = Epoch(2025, 6, 15, 0);
    private static readonly long LaterStay = Epoch(2026, 1, 10, 8);

    private static readonly Lazy<OverlaySelector> Selector = new(() =>
    {
        JsonObject document = Overlay.LoadEmbedded("older-adult-renal").Document;
        document["applies"]!["fraction"] = 1;
        return OverlaySelector.Create(ModelLoader.LoadDefault(), [Overlay.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()))], tail: null);
    });

    [Fact]
    public void GivenFirstAdmissionOneSecondBeforeThe75thBirthday_WhenSelected_ThenNotSelected() =>
        Selector.Value.Select(Seed, Patient(0, LastSecondBeforeBirthday)).ShouldBe(0);

    [Fact]
    public void GivenFirstAdmissionOnThe75thBirthday_WhenSelected_ThenSelected() =>
        Selector.Value.Select(Seed, Patient(1, Birthday)).ShouldBe(1);

    [Fact]
    public void GivenOnlyALaterStayAfterThe75thBirthday_WhenSelected_ThenNotSelected() =>
        Selector.Value.Select(Seed, Patient(2, LastSecondBeforeBirthday, LaterStay)).ShouldBe(0);

    [Fact]
    public void GivenFirstAdmissionOnThe75thBirthdayAndALaterStay_WhenSelected_ThenSelected() =>
        Selector.Value.Select(Seed, Patient(3, Birthday, LaterStay)).ShouldBe(1);

    private static PatientSkeleton Patient(long index, params long[] admissions) =>
        new(index, Birth, "female", [.. admissions.Select((admit, ordinal) => Stay(ordinal, admit))], DeceasedEpoch: null);

    private static StaySkeleton Stay(int ordinal, long admit) =>
        new(ordinal, admit, admit + 2 * 86_400, Bin, EdArrivalEpoch: null, EdDepartEpoch: null, IcuStartEpoch: null, IcuEndEpoch: null);

    private static long Epoch(int year, int month, int day, int hour, int minute = 0, int second = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero).ToUnixTimeSeconds();
}
