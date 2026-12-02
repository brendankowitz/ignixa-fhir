// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Engine;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

public class InMemoryResourceWriterTests
{
    [Fact]
    public void GivenTwoResources_WhenToNdjson_ThenJoinedWithNewlineAndTerminated()
    {
        // Arrange
        var writer = new InMemoryResourceWriter();
        writer.Write(ResourceKind.Patient, """{"id":"a"}"""u8);
        writer.Write(ResourceKind.Patient, """{"id":"b"}"""u8);

        // Act
        var ndjson = writer.ToNdjson(ResourceKind.Patient);

        // Assert
        ndjson.ShouldBe("{\"id\":\"a\"}\n{\"id\":\"b\"}\n");
    }

    [Fact]
    public void GivenNoResources_WhenToNdjson_ThenEmpty() => new InMemoryResourceWriter().ToNdjson(ResourceKind.Patient).ShouldBe(string.Empty);

    [Fact]
    public void GivenResourcesOfTwoKinds_WhenGet_ThenSeparatedByKind()
    {
        // Arrange
        var writer = new InMemoryResourceWriter();
        writer.Write(ResourceKind.Patient, """{"id":"p"}"""u8);
        writer.Write(ResourceKind.Organization, """{"id":"o"}"""u8);

        // Act
        var patients = writer.Get(ResourceKind.Patient);

        // Assert
        patients.Count.ShouldBe(1);
        Encoding.UTF8.GetString(patients[0]).ShouldBe("""{"id":"p"}""");
        writer.Get(ResourceKind.Location).ShouldBeEmpty();
    }

    [Fact]
    public void GivenReusedSourceBuffer_WhenWritten_ThenStoredCopyUnaffected()
    {
        // Arrange
        var writer = new InMemoryResourceWriter();
        var buffer = Encoding.UTF8.GetBytes("""{"id":"a"}""");
        writer.Write(ResourceKind.Patient, buffer);

        // Act
        buffer[7] = (byte)'z';

        // Assert
        writer.ToNdjson(ResourceKind.Patient).ShouldBe("{\"id\":\"a\"}\n");
    }

    [Fact]
    public void GivenAReturnedResourceIsChanged_WhenReadAgain_ThenTheWriterStillHoldsTheOriginal()
    {
        // Arrange
        var writer = new InMemoryResourceWriter();
        writer.Write(ResourceKind.Patient, """{"id":"a"}"""u8);
        IReadOnlyList<byte[]> returned = writer.Get(ResourceKind.Patient);

        // Act
        returned[0][7] = (byte)'z';

        // Assert
        Encoding.UTF8.GetString(writer.Get(ResourceKind.Patient)[0]).ShouldBe("""{"id":"a"}""");
        writer.ToNdjson(ResourceKind.Patient).ShouldBe("{\"id\":\"a\"}\n");
    }

    [Fact]
    public void GivenResourcesWrittenAfterGet_WhenTheEarlierResultIsRead_ThenItIsUnchanged()
    {
        // Arrange
        var writer = new InMemoryResourceWriter();
        writer.Write(ResourceKind.Patient, """{"id":"a"}"""u8);
        IReadOnlyList<byte[]> earlier = writer.Get(ResourceKind.Patient);

        // Act
        writer.Write(ResourceKind.Patient, """{"id":"b"}"""u8);

        // Assert
        earlier.Count.ShouldBe(1);
        writer.Get(ResourceKind.Patient).Count.ShouldBe(2);
    }

    [Fact]
    public void GivenResources_WhenWrittenToNullWriter_ThenCountsPerKind()
    {
        // Arrange
        var writer = new NullResourceWriter();

        // Act
        writer.Write(ResourceKind.Patient, """{"id":"a"}"""u8);
        writer.Write(ResourceKind.Patient, """{"id":"bb"}"""u8);
        writer.Write(ResourceKind.Location, """{}"""u8);

        // Assert
        writer.Resources(ResourceKind.Patient).ShouldBe(2);
        writer.Bytes(ResourceKind.Patient).ShouldBe(21);
        writer.Resources(ResourceKind.Organization).ShouldBe(0);
        writer.TotalResources.ShouldBe(3);
        writer.TotalBytes.ShouldBe(23);
    }
}
