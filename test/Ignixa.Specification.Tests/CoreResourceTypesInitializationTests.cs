// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Reflection;
using System.Runtime;
using System.Runtime.Loader;
using Ignixa.Abstractions;

namespace Ignixa.Specification.Tests;

public class CoreResourceTypesInitializationTests
{
    [Fact]
    public void GivenColdAssembly_WhenCheckingResourceType_ThenSchemaTypeTableIsNotBuilt()
    {
        long lookupIlBytes = MeasureFirstCallInFreshLoadContext(assembly =>
        {
            var isKnown = assembly.GetType("Ignixa.Specification.CoreResourceTypes", throwOnError: true)!
                .GetMethod("IsKnownResourceType", [typeof(FhirVersion), typeof(string), typeof(bool)])!;
            isKnown.Invoke(null, [FhirVersion.R5, "Patient", false]).ShouldBe(true);
        });

        long schemaIlBytes = MeasureFirstCallInFreshLoadContext(assembly =>
        {
            var schema = (IFhirSchemaProvider)Activator.CreateInstance(
                assembly.GetType("Ignixa.Specification.Generated.R5CoreSchemaProvider", throwOnError: true)!)!;
            schema.GetTypeDefinition("Patient").ShouldNotBeNull();
        });

        lookupIlBytes.ShouldBeLessThan(schemaIlBytes / 10, $"lookup compiled {lookupIlBytes:N0} IL bytes; schema type table compiled {schemaIlBytes:N0} IL bytes");
    }

    private static long MeasureFirstCallInFreshLoadContext(Action<Assembly> firstCall)
    {
        var context = new AssemblyLoadContext(nameof(CoreResourceTypesInitializationTests), isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(typeof(CoreResourceTypes).Assembly.Location);
            long before = JitInfo.GetCompiledILBytes(currentThread: true);
            firstCall(assembly);
            return JitInfo.GetCompiledILBytes(currentThread: true) - before;
        }
        finally
        {
            context.Unload();
        }
    }
}
