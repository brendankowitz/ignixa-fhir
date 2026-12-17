// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// Byte-exact comparison of generated output against a checked-in golden file. Every golden starts
/// with one header line <c># engineVersion=N</c> naming the <see cref="CohortInfo.EngineVersion"/>
/// that wrote it; only the content after that line is compared.
/// </summary>
/// <remarks>
/// With <c>COHORT_UPDATE_GOLDEN=1</c> a missing golden is created, and a differing golden is
/// rewritten only when its header version is older than the current engine version. A differing
/// golden written by the current engine version is refused: changed output must bump
/// <see cref="CohortInfo.EngineVersion"/> first.
/// </remarks>
internal static class GoldenFile
{
    public const string UpdateVariable = "COHORT_UPDATE_GOLDEN";

    private const string HeaderPrefix = "# engineVersion=";

    public static void AssertMatches(string goldenPath, ReadOnlySpan<byte> actual) =>
        AssertMatches(goldenPath, actual, Environment.GetEnvironmentVariable(UpdateVariable) == "1");

    /// <summary>The engine version in the header of the golden at <paramref name="goldenPath"/>.</summary>
    public static int StoredVersion(string goldenPath) => ParseHeader(goldenPath, File.ReadAllBytes(goldenPath)).Version;

    internal static void AssertMatches(string goldenPath, ReadOnlySpan<byte> actual, bool update)
    {
        if (!File.Exists(goldenPath))
        {
            if (!update)
            {
                throw new ShouldAssertException(
                    $"Golden file not found: {goldenPath}. Create it by running the test with {UpdateVariable}=1, then inspect it.");
            }

            Write(goldenPath, actual);
            return;
        }

        byte[] stored = File.ReadAllBytes(goldenPath);
        (int storedVersion, int contentStart) = ParseHeader(goldenPath, stored);
        ReadOnlySpan<byte> expected = stored.AsSpan(contentStart);
        if (actual.SequenceEqual(expected))
        {
            return;
        }

        if (update && storedVersion < CohortInfo.EngineVersion)
        {
            Write(goldenPath, actual);
            return;
        }

        int common = actual.CommonPrefixLength(expected);
        string mismatch =
            $"Output differs from golden {goldenPath} at content byte {common} " +
            $"(expected length {expected.Length}, actual length {actual.Length}).";
        throw new ShouldAssertException(update
            ? $"{mismatch} The golden was written by engine version {storedVersion}, the current version: " +
              "bump EngineVersion first and add a row to ENGINE-VERSIONS.md, then regenerate."
            : $"{mismatch} An intentional change must bump CohortInfo.EngineVersion, add a row to ENGINE-VERSIONS.md " +
              $"and regenerate with {UpdateVariable}=1.");
    }

    private static (int Version, int ContentStart) ParseHeader(string goldenPath, byte[] stored)
    {
        int newline = Array.IndexOf(stored, (byte)'\n');
        string header = newline < 0 ? string.Empty : Encoding.UTF8.GetString(stored, 0, newline);
        if (!header.StartsWith(HeaderPrefix, StringComparison.Ordinal)
            || !int.TryParse(header.AsSpan(HeaderPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int version))
        {
            throw new ShouldAssertException($"Golden file {goldenPath} must start with a '{HeaderPrefix}N' line.");
        }

        return (version, newline + 1);
    }

    private static void Write(string goldenPath, ReadOnlySpan<byte> content)
    {
        byte[] header = Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{HeaderPrefix}{CohortInfo.EngineVersion}\n"));
        Directory.CreateDirectory(Path.GetDirectoryName(goldenPath)!);
        using var stream = new FileStream(goldenPath, FileMode.Create, FileAccess.Write);
        stream.Write(header);
        stream.Write(content);
    }
}
