// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Sinks;

public class RunLocationTests
{
    private static string Wd => Path.GetFullPath(Path.GetTempPath());

    // Windows forms are asserted for classification only: CI runs on Linux, where their LocalPath differs.
    [Theory]
    [InlineData(@"C:\runs\a")]
    [InlineData("C:/runs/a")]
    [InlineData(@"\\server\share\runs")]
    [InlineData("relative/out")]
    [InlineData("C:")]
    [InlineData("c://runs")]
    [InlineData("/runs/a")]
    [InlineData("./out")]
    public void GivenLocalForms_WhenParsed_ThenLocal(string value)
    {
        // Act
        var location = RunLocation.Parse(value, Wd);

        // Assert
        location.ShouldSatisfyAllConditions(
            () => location.IsLocal.ShouldBeTrue(),
            () => location.LocalPath.ShouldNotBeNull(),
            () => location.Uri.ShouldBeNull());
    }

    [Fact]
    public void GivenRelative_WhenParsed_ThenResolvedAgainstWorkingDirectory() =>
        RunLocation.Parse("out", Wd).LocalPath.ShouldBe(Path.GetFullPath(Path.Combine(Wd, "out")));

    [Fact]
    public void GivenRelativeWithDotSegments_WhenParsed_ThenNormalized() =>
        RunLocation.Parse("a/../b/./out", Wd).LocalPath.ShouldBe(Path.GetFullPath(Path.Combine(Wd, "b", "out")));

    [Theory]
    [InlineData("az://acct/c", "az")]
    [InlineData("https://acct.example.org/container/run", "https")]
    [InlineData("S3://bucket/prefix", "s3")]
    public void GivenSchemeUri_WhenParsed_ThenRemoteWithScheme(string value, string scheme)
    {
        // Act
        var location = RunLocation.Parse(value, Wd);

        // Assert
        location.ShouldSatisfyAllConditions(
            () => location.IsLocal.ShouldBeFalse(),
            () => location.LocalPath.ShouldBeNull(),
            () => location.Uri.ShouldNotBeNull().Scheme.ShouldBe(scheme));
    }

    [Fact]
    public void GivenFileUri_WhenParsed_ThenConvertedToLocalPath()
    {
        // Arrange
        var path = Path.Combine(Wd, "file-uri-run");
        var value = new Uri(path).AbsoluteUri;

        // Act
        var location = RunLocation.Parse(value, Wd);

        // Assert
        location.ShouldSatisfyAllConditions(
            () => location.IsLocal.ShouldBeTrue(),
            () => location.LocalPath.ShouldBe(path),
            () => location.Uri.ShouldBeNull());
    }

    [Fact]
    public void GivenFileUriWithHost_WhenParsed_ThenArgumentException() =>
        Should.Throw<ArgumentException>(() => RunLocation.Parse("file://server/share/runs", Wd)).Message.ShouldContain("host");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void GivenBlank_WhenParsed_ThenArgumentException(string value) =>
        Should.Throw<ArgumentException>(() => RunLocation.Parse(value, Wd));

    [Theory]
    [InlineData("https:/x/y")]
    [InlineData("az:acct/c")]
    [InlineData("s3:")]
    public void GivenASchemeWithoutSlashes_WhenParsed_ThenArgumentExceptionRatherThanALocalPath(string value) =>
        Should.Throw<ArgumentException>(() => RunLocation.Parse(value, Wd)).Message.ShouldContain("'//'");

    [Fact]
    public void GivenAzScheme_WhenSinkCreated_ThenUnsupportedNamesScheme() =>
        Should.Throw<NotSupportedException>(() => RunSinkFactory.Create(RunLocation.Parse("az://acct/c", Wd))).Message.ShouldContain("'az'");

    [Fact]
    public void GivenSchemeUriWithSecretQuery_WhenSinkCreated_ThenMessageOmitsQuery() =>
        Should.Throw<NotSupportedException>(() => RunSinkFactory.Create(RunLocation.Parse("https://acct.example.org/c?sig=secret", Wd))).Message.ShouldNotContain("secret");

    [Fact]
    public void GivenLocal_WhenSinkCreated_ThenLocalFileSink() =>
        RunSinkFactory.Create(RunLocation.Parse("out", Wd)).ShouldBeOfType<LocalFileSink>();
}
