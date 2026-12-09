// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.DataQuality;

/// <summary>
/// The closed catalogue of data-quality faults: each is a kind of messiness observed in real acute-care data, and
/// nothing outside this list is ever injected. Values are frozen (they feed <see cref="FaultDecisions"/>). The cohort
/// engine (<c>Ignixa.FhirFakes.Cohort</c>) applies every kind; <see cref="DataQualityPipeline"/> applies those that make
/// sense on a single resource.
/// </summary>
public enum FaultKind
{
    /// <summary>A unit written with a case or spelling variant of the usual unit.</summary>
    UnitVariant = 0,

    /// <summary>A numeric value without its unit.</summary>
    MissingUnit = 1,

    /// <summary>A placeholder number such as 999999 recorded in place of a measurement.</summary>
    SentinelValue = 2,

    /// <summary>A physiologically implausible reading.</summary>
    ImplausibleValue = 3,

    /// <summary>A decimal value written with binary floating-point noise in its trailing digits.</summary>
    FloatNoise = 4,

    /// <summary>A dateTime written as a date only.</summary>
    ReducedDatePrecision = 5,

    /// <summary>Text with trailing whitespace.</summary>
    TrailingWhitespace = 6,

    /// <summary>Text replaced by a run of underscores.</summary>
    PlaceholderText = 7,

    /// <summary>A coded element carrying free text only, with no coding.</summary>
    FreeTextCode = 8,

    /// <summary>A code in a local code system instead of the standard terminology.</summary>
    CodeSystemFallback = 9,

    /// <summary>An optional element or reference left out.</summary>
    DroppedOptionalLink = 10,

    /// <summary>A second copy of a resource, identical apart from its id.</summary>
    ExactDuplicate = 11,

    /// <summary>A distinct resource that reuses another resource's business identifier.</summary>
    DuplicateIdentifier = 12,

    /// <summary>A result whose status is <c>corrected</c> rather than <c>final</c>.</summary>
    CorrectedStatus = 13,

    /// <summary>A generic, repeated comment text instead of a specific one.</summary>
    BoilerplateNarrative = 14,
}
