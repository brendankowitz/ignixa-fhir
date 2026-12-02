// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// The closed set of chain names the engine reads from <c>chains</c>. A chain that is absent produces no children; a
/// name outside this set is a validation error, since a misspelt chain would otherwise silently produce none.
/// </summary>
internal static class ChainNames
{
    /// <summary>Hospital medication orders to their pharmacy dispenses.</summary>
    public const string RequestToDispense = "requestToDispense";

    /// <summary>Hospital medication orders to their ward administrations.</summary>
    public const string RequestToAdministration = "requestToAdministration";

    /// <summary>Microbiology cultures to the organisms they grow.</summary>
    public const string TestToOrganism = "testToOrganism";

    /// <summary>Grown organisms to their antibiotic susceptibilities.</summary>
    public const string OrganismToSusceptibility = "organismToSusceptibility";

    /// <summary>Every known chain name, in ordinal order.</summary>
    public static readonly IReadOnlyList<string> All = [OrganismToSusceptibility, RequestToAdministration, RequestToDispense, TestToOrganism];
}
