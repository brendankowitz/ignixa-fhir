// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// One hospital stay of a <see cref="PatientSkeleton"/>. Times are UTC epoch seconds with
/// <see cref="AdmitEpoch"/> ≤ <see cref="DischargeEpoch"/>. ED times are both set or both absent, with
/// <see cref="EdArrivalEpoch"/> ≤ <see cref="EdDepartEpoch"/> = <see cref="AdmitEpoch"/>; ICU times are
/// both set or both absent and lie within [<see cref="AdmitEpoch"/>, <see cref="DischargeEpoch"/>].
/// </summary>
/// <param name="Ordinal">Zero-based position of the stay in the patient's timeline.</param>
/// <param name="AdmitEpoch">Hospital admission.</param>
/// <param name="DischargeEpoch">Hospital discharge.</param>
/// <param name="LosBin">Name of the topology LOS bin the stay's length falls in.</param>
/// <param name="EdArrivalEpoch">ED arrival, for stays that arrive through the ED.</param>
/// <param name="EdDepartEpoch">The ED-to-hospital hand-over, for stays that arrive through the ED. The ED visit as written
/// ends at <see cref="Providers.EncountersProvider.EdEnd"/>, which bounds the visit's events and with the
/// <c>edEndsBeforeAdmission</c> quirk is usually earlier.</param>
/// <param name="IcuStartEpoch">ICU start, for stays with an ICU stay.</param>
/// <param name="IcuEndEpoch">ICU end, for stays with an ICU stay.</param>
internal sealed record StaySkeleton(
    int Ordinal,
    long AdmitEpoch,
    long DischargeEpoch,
    string LosBin,
    long? EdArrivalEpoch,
    long? EdDepartEpoch,
    long? IcuStartEpoch,
    long? IcuEndEpoch);
