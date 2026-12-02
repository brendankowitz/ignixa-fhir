// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>The optional parts of an order's dosage instruction (see <see cref="DosageTemplate.RequestInstruction"/>).</summary>
[Flags]
internal enum RequestDosageParts
{
    /// <summary>The text and route alone (and the infusion duration of an infused entry).</summary>
    None = 0,

    /// <summary>The timing's frequency code.</summary>
    TimingCode = 1,

    /// <summary>The dose, as <c>doseAndRate[].doseQuantity</c>.</summary>
    Dose = 2,

    /// <summary>The maximum doses per day, as <c>maxDosePerPeriod</c>.</summary>
    MaxDose = 4,
}
