// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Naming facts about a <see cref="ResourceKind"/>.
/// </summary>
/// <param name="Kind">The kind described.</param>
/// <param name="Name">The PascalCase enum name, e.g. <c>LabObservation</c>.</param>
/// <param name="ResourceType">The FHIR R4 resource type emitted for the kind, e.g. <c>Observation</c>.</param>
/// <param name="PathSegment">The kebab-case name used in output paths, e.g. <c>lab-observation</c>.</param>
public sealed record ResourceKindInfo(ResourceKind Kind, string Name, string ResourceType, string PathSegment);
