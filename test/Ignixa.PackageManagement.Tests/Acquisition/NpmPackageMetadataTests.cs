using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Ignixa.PackageManagement.Models;
using Shouldly;

#pragma warning disable CA2025 // Responses transfer ownership to the awaited acquirer.

namespace Ignixa.PackageManagement.Tests.Acquisition;

public class NpmPackageMetadataTests
{
    [Theory]
    [InlineData("test.pkg", "1.2.3")]
    [InlineData("@scope/test_pkg", "1.2.3-rc.1+build.7")]
    public async Task GivenMissingVersionEndpoint_WhenPackageMetadataExists_ThenVerifiesOnlyTheExactVersion(string name, string version)
    {
        using var registry = new SyntheticNpmRegistry
        {
            Tarball = SyntheticNpmRegistry.CreateTarball(
                $$$"""{"name":"{{{name}}}","version":"{{{version}}}","fhirVersion":"4.0.1"}""")
        };
        byte[] selected = registry.Metadata(name, version);
        byte[] metadata = Encoding.UTF8.GetBytes(
            $$$"""{"name":"{{{name}}}","dist-tags":{"latest":"9.9.9"},"versions":{"9.9.9":{},"{{{version}}}":{{{Encoding.UTF8.GetString(selected)}}}}}""");
        string packageUri = "https://registry.test/npm/" + Uri.EscapeDataString(name);
        registry.Respond = (request, _, _) => Task.FromResult(
            request.RequestUri!.Host != "registry.test" ? registry.Bytes(registry.Tarball) :
            request.RequestUri.AbsoluteUri == packageUri ? registry.Bytes(metadata) :
            registry.Bytes([], HttpStatusCode.NotFound));
        using var acquirer = registry.Acquirer((_, uri, _) => ValueTask.FromResult<AuthenticationHeaderValue?>(
            uri.Host == "registry.test" ? new("Bearer", "registry-only") : null));

        AcquiredNpmPackage result = await acquirer.AcquireAsync(
            new NpmPackageIdentity(name, version), SyntheticNpmRegistry.Policy(), CancellationToken.None);

        result.Identity.ShouldBe(new NpmPackageIdentity(name, version));
        result.Integrity.Integrity.ShouldBe(registry.Integrity);
        registry.Requests.Select(r => r.Uri).ShouldBe([
            packageUri + "/" + Uri.EscapeDataString(version), packageUri, SyntheticNpmRegistry.Artifact]);
        registry.Requests.Select(r => r.Authorization).ShouldBe(["Bearer registry-only", "Bearer registry-only", null]);
        registry.Bodies.ShouldAllBe(body => body.Disposed);
    }

    [Theory]
    [InlineData("missing-version", PackageAcquisitionError.HttpFailure)]
    [InlineData("package-name", PackageAcquisitionError.MetadataIdentityMismatch)]
    [InlineData("selected-name", PackageAcquisitionError.MetadataIdentityMismatch)]
    [InlineData("selected-version", PackageAcquisitionError.MetadataIdentityMismatch)]
    [InlineData("duplicate-version", PackageAcquisitionError.InvalidMetadata)]
    [InlineData("duplicate-versions", PackageAcquisitionError.InvalidMetadata)]
    [InlineData("versions-shape", PackageAcquisitionError.InvalidMetadata)]
    [InlineData("missing-integrity", PackageAcquisitionError.MissingIntegrity)]
    [InlineData("untrusted-artifact", PackageAcquisitionError.UntrustedUri)]
    public async Task GivenInvalidPackageMetadata_WhenVersionEndpointIsMissing_ThenRejectsBeforeArtifact(
        string failure, PackageAcquisitionError expected)
    {
        using var registry = new SyntheticNpmRegistry();
        string selected = Encoding.UTF8.GetString(failure switch
        {
            "selected-name" => registry.Metadata(name: "other"),
            "selected-version" => registry.Metadata(version: "9.9.9"),
            "untrusted-artifact" => registry.Metadata(artifact: "https://untrusted.test/package.tgz"),
            "missing-integrity" => Encoding.UTF8.GetBytes(
                $$$"""{"name":"test.pkg","version":"1.2.3","dist":{"tarball":"{{{SyntheticNpmRegistry.Artifact}}}"}}"""),
            _ => registry.Metadata()
        });
        string versions = failure switch
        {
            "missing-version" => $$$"""{"9.9.9":{{{selected}}}}""",
            "duplicate-version" => $$$"""{"1.2.3":{{{selected}}},"\u0031.2.3":{{{selected}}}}""",
            "versions-shape" => "[]",
            _ => $$$"""{"1.2.3":{{{selected}}}}"""
        };
        string name = failure == "package-name" ? "other" : "test.pkg";
        string duplicate = failure == "duplicate-versions" ? ",\"versions\":{}" : "";
        byte[] metadata = Encoding.UTF8.GetBytes($$$"""{"name":"{{{name}}}","versions":{{{versions}}}{{{duplicate}}}}""");
        registry.Respond = (_, count, _) => Task.FromResult(count == 1
            ? registry.Bytes([], HttpStatusCode.NotFound) : registry.Bytes(metadata));
        using var acquirer = registry.Acquirer();

        var error = await Should.ThrowAsync<PackageAcquisitionException>(() =>
            acquirer.AcquireAsync(SyntheticNpmRegistry.Identity, SyntheticNpmRegistry.Policy(), CancellationToken.None));

        error.Error.ShouldBe(expected);
        error.StatusCode.ShouldBe(failure == "missing-version" ? HttpStatusCode.NotFound : null);
        registry.Requests.Count.ShouldBe(2);
        registry.Bodies.ShouldAllBe(body => body.Disposed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenOversizePackageMetadata_WhenVersionEndpointIsMissing_ThenEnforcesTheMetadataLimit(bool declared)
    {
        using var registry = new SyntheticNpmRegistry();
        byte[] metadata = Encoding.UTF8.GetBytes(
            $$$"""{"name":"test.pkg","versions":{"1.2.3":{{{Encoding.UTF8.GetString(registry.Metadata())}}}}}""");
        registry.Respond = (_, count, _) => Task.FromResult(count == 1
            ? registry.Bytes([], HttpStatusCode.NotFound)
            : registry.Bytes(metadata, declaredLength: declared ? metadata.Length : null));
        using var acquirer = registry.Acquirer();

        var error = await Should.ThrowAsync<PackageAcquisitionException>(() => acquirer.AcquireAsync(
            SyntheticNpmRegistry.Identity, SyntheticNpmRegistry.Policy(metadataBytes: metadata.Length - 1), CancellationToken.None));

        error.Error.ShouldBe(PackageAcquisitionError.MetadataSizeLimit);
        registry.Requests.Count.ShouldBe(2);
        registry.Bodies.Last().BytesRead.ShouldBe(declared ? 0 : metadata.Length);
        registry.Bodies.ShouldAllBe(body => body.Disposed);
    }
}
