// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Samples each patient's <see cref="PatientSkeleton"/> (including whether they die, at their last discharge) from the
/// model's population, timeline and topology sections. Stateless after construction and safe to share across threads.
/// </summary>
/// <remarks>
/// <para>
/// Every decision draws from its own <see cref="DrawKey"/> scope under <see cref="ProviderIds.Skeleton"/>,
/// with slot 0 for patient-level decisions and the stay ordinal for per-stay ones, so a skeleton is a
/// pure function of (seed, patient index, model). Scope values are frozen: changing one changes output.
/// </para>
/// <para>
/// Each stay starts at its arrival: the first at birth plus <c>ageAtFirstAdmission</c>, later ones at the
/// previous discharge plus <c>interAdmissionGapDays</c>. ED stays are admitted <c>edToAdmissionHours</c>
/// after arrival; other stays are admitted on arrival. Anchoring on arrival keeps ED visits from
/// overlapping the previous stay or preceding birth.
/// </para>
/// </remarks>
internal sealed class SkeletonSampler
{
    private const ulong BirthScope = 1;
    private const ulong GenderScope = 2;
    private const ulong StayCountScope = 3;
    private const ulong AgeAtFirstAdmissionScope = 4;
    private const ulong GapScope = 5;
    private const ulong EdPresenceScope = 6;
    private const ulong EdToAdmissionScope = 7;
    private const ulong LosScope = 8;
    private const ulong IcuPresenceScope = 9;
    private const ulong IcuLosScope = 10;
    private const ulong IcuStartScope = 11;
    private const ulong DeceasedScope = 12;

    private const double SecondsPerDay = CivilCalendar.SecondsPerDay;
    private const double SecondsPerHour = 3600.0;

    private readonly IDistribution _birthYear;
    private readonly IDistribution _ageAtFirstAdmission;
    private readonly ICategoricalDistribution _gender;
    private readonly IDistribution _interAdmissionGapDays;
    private readonly IDistribution _edToAdmissionHours;
    private readonly IDistribution _staysPerPatient;
    private readonly IDistribution _losDays;
    private readonly IDistribution _icuLosDays;
    private readonly double _edShare;
    private readonly double _icuShare;
    private readonly double _deceasedShare;
    private readonly LosBinner _losBinner;

    public SkeletonSampler(EffectiveModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        PopulationSection population = model.Model.Population;
        TimelineSection timeline = model.Model.Timeline;
        TopologySection topology = model.Model.Topology;

        _birthYear = DistributionFactory.Create(population.BirthYear, "$.population.birthYear");
        _ageAtFirstAdmission = DistributionFactory.Create(population.AgeAtFirstAdmission, "$.population.ageAtFirstAdmission");
        _gender = DistributionFactory.CreateCategorical(population.Gender, "$.population.gender");
        _interAdmissionGapDays = DistributionFactory.Create(timeline.InterAdmissionGapDays, "$.timeline.interAdmissionGapDays");
        _edToAdmissionHours = DistributionFactory.Create(timeline.EdToAdmissionHours, "$.timeline.edToAdmissionHours");
        _staysPerPatient = DistributionFactory.Create(topology.StaysPerPatient, "$.topology.staysPerPatient");
        _losDays = DistributionFactory.Create(topology.LosDays, "$.topology.losDays");
        _icuLosDays = DistributionFactory.Create(topology.IcuLosDays, "$.topology.icuLosDays");
        _edShare = topology.EdShare;
        _icuShare = topology.IcuShare;
        _deceasedShare = population.DeceasedShare;
        _losBinner = new LosBinner(topology.LosBins);
    }

    public PatientSkeleton Sample(ulong seed, long patientIndex)
    {
        double birthYear = _birthYear.Sample(Uniform(seed, patientIndex, BirthScope, 0));
        string gender = _gender.Pick(Uniform(seed, patientIndex, GenderScope, 0));

        // Validation guarantees at least 1, and rounding a value of at least 1 cannot go below it.
        int stayCount = (int)Round(_staysPerPatient.Sample(Uniform(seed, patientIndex, StayCountScope, 0)));
        double ageAtFirstAdmission = _ageAtFirstAdmission.Sample(Uniform(seed, patientIndex, AgeAtFirstAdmissionScope, 0));

        var stays = new StaySkeleton[stayCount];
        long arrival = FractionalYearToEpochSeconds(birthYear + ageAtFirstAdmission);
        for (int ordinal = 0; ordinal < stayCount; ordinal++)
        {
            ulong slot = (ulong)ordinal;
            if (ordinal > 0)
            {
                arrival = stays[ordinal - 1].DischargeEpoch + ToSeconds(_interAdmissionGapDays.Sample(Uniform(seed, patientIndex, GapScope, slot)), SecondsPerDay);
            }

            stays[ordinal] = SampleStay(seed, patientIndex, ordinal, arrival);
        }

        long? deceased = Uniform(seed, patientIndex, DeceasedScope, 0) < _deceasedShare ? stays[^1].DischargeEpoch : null;
        return new PatientSkeleton(patientIndex, FractionalYearToEpochSeconds(birthYear), gender, stays, deceased);
    }

    private StaySkeleton SampleStay(ulong seed, long patientIndex, int ordinal, long arrival)
    {
        ulong slot = (ulong)ordinal;
        long admit = arrival;
        long? edArrival = null;
        long? edDepart = null;
        if (Uniform(seed, patientIndex, EdPresenceScope, slot) < _edShare)
        {
            admit = arrival + ToSeconds(_edToAdmissionHours.Sample(Uniform(seed, patientIndex, EdToAdmissionScope, slot)), SecondsPerHour);
            edArrival = arrival;
            edDepart = admit;
        }

        long los = ToSeconds(_losDays.Sample(Uniform(seed, patientIndex, LosScope, slot)), SecondsPerDay);
        long? icuStart = null;
        long? icuEnd = null;
        if (Uniform(seed, patientIndex, IcuPresenceScope, slot) < _icuShare)
        {
            long icuLos = Math.Min(ToSeconds(_icuLosDays.Sample(Uniform(seed, patientIndex, IcuLosScope, slot)), SecondsPerDay), los);
            icuStart = admit + (long)Round(Uniform(seed, patientIndex, IcuStartScope, slot) * (los - icuLos));
            icuEnd = icuStart + icuLos;
        }

        return new StaySkeleton(ordinal, admit, admit + los, _losBinner.Bin(los / SecondsPerDay), edArrival, edDepart, icuStart, icuEnd);
    }

    /// <summary>
    /// Converts a fractional calendar year to epoch seconds: the whole part names the year and the
    /// fraction is the elapsed share of that year's actual length (365 or 366 days).
    /// </summary>
    private static long FractionalYearToEpochSeconds(double fractionalYear)
    {
        double wholeYear = Math.Floor(fractionalYear);
        long year = (long)wholeYear;
        long firstDay = CivilCalendar.DaysFromCivil(year, 1, 1);
        long daysInYear = CivilCalendar.DaysFromCivil(year + 1, 1, 1) - firstDay;
        return (firstDay * CivilCalendar.SecondsPerDay) + ToSeconds((fractionalYear - wholeYear) * daysInYear, SecondsPerDay);
    }

    private static long ToSeconds(double amount, double secondsPerUnit) => (long)Round(amount * secondsPerUnit);

    // IEEE rounding, identical on every machine; half away from zero so .5 never depends on parity.
    private static double Round(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    private static double Uniform(ulong seed, long patientIndex, ulong scope, ulong slot) =>
        KeyedRandom.Uniform(new DrawKey(seed, patientIndex, ProviderIds.Skeleton, scope, slot));
}
