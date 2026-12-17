// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

public class DeterministicIdsTests
{
    private const string UuidV8Pattern = "^[0-9a-f]{8}-[0-9a-f]{4}-8[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$";

    [Fact]
    public void GivenInputs_WhenDerived_ThenUuidV8() =>
        DeterministicIds.Derive(42, 1, 2, 3, "p").ShouldMatch(UuidV8Pattern);

    [Theory]
    [InlineData(43UL, 1UL, 2u, 3L, "p")]
    [InlineData(42UL, 9UL, 2u, 3L, "p")]
    [InlineData(42UL, 1UL, 9u, 3L, "p")]
    [InlineData(42UL, 1UL, 2u, 9L, "p")]
    [InlineData(42UL, 1UL, 2u, 3L, "q")]
    public void GivenOneInputChanged_WhenDerived_ThenDiffers(ulong seed, ulong domain, uint discriminator, long scope, string localKey) =>
        DeterministicIds.Derive(seed, domain, discriminator, scope, localKey).ShouldNotBe(DeterministicIds.Derive(42, 1, 2, 3, "p"));

    [Fact]
    public void GivenManyKeys_WhenDerived_ThenAllUuidV8AndDistinct()
    {
        // Act
        string[] ids = [.. Enumerable.Range(0, 5_000).Select(i => DeterministicIds.Derive(7, 1, 2, i % 50, $"k-{i}"))];

        // Assert
        ids.ShouldAllBe(id => Regex.IsMatch(id, UuidV8Pattern));
        ids.Distinct(StringComparer.Ordinal).Count().ShouldBe(ids.Length);
    }
}
