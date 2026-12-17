// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of the medication kinds: one profile per kind, which also tells apart the kinds that share a
/// resource type, and one identifier system per resource type. RxNorm, the default code system of their codes (a drug may name its own), lives in the
/// emitters.
/// </summary>
internal sealed record MedicationShape(
    string RequestProfile,
    string HospitalDispenseProfile,
    string EdDispenseProfile,
    string EdStatementProfile,
    string HospitalAdministrationProfile,
    string IcuAdministrationProfile,
    string RequestIdentifierSystem,
    string DispenseIdentifierSystem,
    string StatementIdentifierSystem,
    string AdministrationIdentifierSystem);
