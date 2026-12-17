// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of one charting kind: canonicals that are the same for every row, and the
/// <c>http://terminology.hl7.org/CodeSystem/observation-category</c> code of the kind (such as <c>vital-signs</c>).
/// </summary>
internal sealed record ChartShape(string Profile, string IdentifierSystem, string CodeSystem, string Category);
