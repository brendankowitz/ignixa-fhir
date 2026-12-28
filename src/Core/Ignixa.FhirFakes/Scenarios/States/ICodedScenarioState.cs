// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes.Scenarios.States;

/// <summary>
/// A state whose output is defined by a code. <see cref="ScenarioStateRunner"/> includes the code in the state's
/// entropy key, so inserting a state with a different code never shifts this state's values.
/// </summary>
internal interface ICodedScenarioState
{
    FhirCode Code { get; }
}
