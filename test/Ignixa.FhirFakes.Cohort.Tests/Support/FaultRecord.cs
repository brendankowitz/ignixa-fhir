// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>One fault a <see cref="RecordingFaultLedger"/> received.</summary>
internal sealed record FaultRecord(ResourceKind Kind, string ResourceId, FaultKind Fault);
