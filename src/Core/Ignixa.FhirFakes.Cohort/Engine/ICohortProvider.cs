// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// One part of the cohort: reads its slice of the model and emits its kinds for one patient.
/// </summary>
/// <remarks>
/// Implementations are immutable after construction and draw only from <see cref="DrawKey"/>s
/// carrying their own <see cref="ProviderId"/>, so changing one provider's model section never changes
/// another provider's bytes (guarantee 5).
/// </remarks>
internal interface ICohortProvider
{
    /// <summary>The provider's frozen <see cref="Primitives.ProviderIds"/> value.</summary>
    int ProviderId { get; }

    /// <summary>A short name for diagnostics.</summary>
    string Name { get; }

    /// <summary>Emits this provider's resources for <paramref name="patient"/>, synchronously and in a fixed order.</summary>
    void Generate(PatientContext patient, IResourceWriter writer);
}
