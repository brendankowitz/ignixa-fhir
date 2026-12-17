// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// A patient's backbone, read by every provider: birth, gender, hospital stays and an in-hospital death. Produced by
/// <see cref="SkeletonSampler"/> as a pure function of (seed, patient index, model).
/// </summary>
/// <remarks>
/// Record equality compares <see cref="Stays"/> by reference, so two separately sampled skeletons are
/// never <c>==</c>; compare them structurally.
/// </remarks>
/// <param name="PatientIndex">The patient's index in the run.</param>
/// <param name="BirthEpoch">Birth instant in UTC epoch seconds.</param>
/// <param name="Gender">FHIR administrative gender.</param>
/// <param name="Stays">At least one stay, ordered by admission and non-overlapping, each starting
/// (at ED arrival when present) no earlier than the previous discharge.</param>
/// <param name="DeceasedEpoch">For a patient who dies, the discharge of the last stay (an in-hospital death, never before
/// birth or any recorded stay); otherwise null. In the skeleton because both the Patient and the last stay's discharge
/// disposition depend on it.</param>
internal sealed record PatientSkeleton(long PatientIndex, long BirthEpoch, string Gender, IReadOnlyList<StaySkeleton> Stays, long? DeceasedEpoch);
