using Ignixa.Api.E2ETests._Infrastructure;
using Ignixa.DataLayer.SqlServer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ignixa.SearchParameterReindexCutoffReplay;

/// <summary>
/// The real server on SQL Server with its waits shortened. The watcher still completes a stalled transaction
/// (3 s) long before the drain gives up (30 min), as it does with the shipped values (5 min against 30 min).
/// </summary>
public sealed class ReplayFixture : IgnixaApiFixture
{
    internal MergeGate Gate => (MergeGate)Services.GetRequiredService<ISqlExecutionService>();

    protected override bool ReindexAutoStart => true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseSetting("SqlServer:AutomaticSchemaDeploymentEnabled", "true");
        builder.UseSetting("TransactionWatcher:ScanInterval", "00:00:01");
        builder.UseSetting("TransactionWatcher:StallThreshold", "00:00:03");
        builder.UseSetting("Conformance:MaxStaleness", "00:00:01");
        builder.UseSetting("Conformance:TransitionGrace", "00:00:02");
        builder.UseSetting("Conformance:TransitionSafetyMargin", "00:00:01");
        builder.UseSetting("Conformance:ClockSkewAllowance", "00:00:00");
        builder.UseSetting("Conformance:SyncIntervalSeconds", "1");
        builder.UseSetting("Reindex:BarrierDelay", "00:00:01");
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            var registration = services.Last(service => service.ServiceType == typeof(ISqlExecutionService));
            services.AddSingleton<ISqlExecutionService>(provider =>
                new MergeGate((ISqlExecutionService)registration.ImplementationFactory!(provider)));
        });
    }
}
