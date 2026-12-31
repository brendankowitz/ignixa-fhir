using Ignixa.Application.Features.Conformance;
using Ignixa.Conformance.Events.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ignixa.Application.Tests;

internal static class TestConformanceBarrierRetryPolicy
{
    public static ConformanceBarrierRetryPolicy Create(ISourceEventStore? eventStore = null) =>
        new(
            TestConformanceRefresher.Create(new ConformanceState(), eventStore),
            Options.Create(new ConformanceTransitionOptions()),
            NullLogger<ConformanceBarrierRetryPolicy>.Instance);
}
