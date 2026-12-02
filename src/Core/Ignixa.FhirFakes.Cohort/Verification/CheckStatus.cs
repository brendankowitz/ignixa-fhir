// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>The outcome of one <see cref="VerificationCheck"/>.</summary>
internal enum CheckStatus
{
    /// <summary>The measured value is within the threshold.</summary>
    Pass,

    /// <summary>The measured value exceeds the threshold, or the sample holds what the model rules out.</summary>
    Fail,

    /// <summary>The sample cannot speak to the check, for example because the learner suppressed the cell.</summary>
    Skip,

    /// <summary>
    /// The sample holds something the check reports without failing: messiness the closed fault catalogue does not
    /// classify. A warning never fails verification.
    /// </summary>
    Warn,
}
