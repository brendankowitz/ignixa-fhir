// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests;

/// <summary>
/// Output must be identical on any machine, so the library, and the Ignixa.FhirFakes folders it builds on, may not touch
/// APIs whose results vary by platform, clock, process or runtime (transcendental math, randomness, wall clocks,
/// per-process hash codes, host time zones).
/// </summary>
public class BannedApiGuardTests
{
    private static readonly string[] ScannedDirectories =
    [
        Path.Combine("src", "Core", "Ignixa.FhirFakes.Cohort"),
        Path.Combine("src", "Core", "Ignixa.FhirFakes", "Determinism"),
        Path.Combine("src", "Core", "Ignixa.FhirFakes", "Terminology"),
        Path.Combine("src", "Core", "Ignixa.FhirFakes", "DataQuality"),
    ];

    private static readonly string CalibrationRun = Path.Combine("Operations", "CalibrationRun.cs");

    private static readonly BannedApi[] Banned =
    [
        .. new[]
        {
            "Math.Exp(", "Math.Log(", "Math.Log10(", "Math.Pow(", "Math.Sin(", "Math.Cos(", "MathF.", "FusedMultiplyAdd",
            "new Random(", "Random.Shared", "Guid.NewGuid", "DateTime.UtcNow", "DateTime.Now", "DateTimeOffset.UtcNow",
            "DateTimeOffset.Now", "GetHashCode(", "TimeZoneInfo",
        }.Select(literal => new BannedApi(literal, new Regex(BannedLiteral(literal), RegexOptions.CultureInvariant), ExemptFile: null)),
        new BannedApi("HashCode", new Regex(@"\bHashCode\b", RegexOptions.CultureInvariant), ExemptFile: null),
        new BannedApi("Random", new Regex(@"\bRandom\b", RegexOptions.CultureInvariant), ExemptFile: null),
        new BannedApi("using static System.Math", new Regex(@"\busing\s+static\s+System\.Math", RegexOptions.CultureInvariant), ExemptFile: null),
        new BannedApi("Stopwatch", new Regex("Stopwatch", RegexOptions.CultureInvariant), ExemptFile: CalibrationRun),
    ];

    [Fact]
    public void GivenLibSources_WhenScanned_ThenNoNondeterministicApis()
    {
        // Arrange
        string repoRoot = RepoRoot.Find();
        List<(string Directory, string File)> files =
        [
            .. ScannedDirectories.SelectMany(directory => Directory
                .EnumerateFiles(Path.Combine(repoRoot, directory), "*.cs", SearchOption.AllDirectories)
                .Where(file => !IsBuildOutput(Path.GetRelativePath(Path.Combine(repoRoot, directory), file)))
                .Select(file => (directory, file))),
        ];

        // Act
        List<string> offenders = [];
        foreach ((string directory, string file) in files)
        {
            string relative = Path.GetRelativePath(Path.Combine(repoRoot, directory), file);
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (BannedApi api in Banned)
                {
                    if (api.Pattern.IsMatch(lines[i]) && !string.Equals(relative, api.ExemptFile, StringComparison.OrdinalIgnoreCase))
                    {
                        offenders.Add($"{Path.Combine(directory, relative)}:{i + 1}: {api.Name}");
                    }
                }
            }
        }

        // Assert
        foreach (string directory in ScannedDirectories)
        {
            files.ShouldContain(entry => entry.Directory == directory, $"Expected sources under {directory}; the scan path may be wrong.");
        }

        offenders.ShouldBeEmpty("Nondeterministic APIs are banned in the cohort library and the Fakes code it builds on:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    // The literal, escaped. A Math member is matched only when Math is not the tail of a longer identifier, so the
    // deterministic DeterministicMath.Log is allowed while Math.Log and System.Math.Log are not.
    private static string BannedLiteral(string literal) =>
        literal.StartsWith("Math", StringComparison.Ordinal) ? @"(?<![\w])" + Regex.Escape(literal) : Regex.Escape(literal);

    private static bool IsBuildOutput(string relativePath) =>
        relativePath
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment is "bin" or "obj");

    private sealed record BannedApi(string Name, Regex Pattern, string? ExemptFile);
}
