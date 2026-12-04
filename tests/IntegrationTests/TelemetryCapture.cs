using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using OpenTelemetry;
using OpenTelemetry.Trace;
using server.Common.Telemetry;

namespace IntegrationTests;

/// <summary>
/// Collects the API's logs and finished trace spans in memory. Add it with
/// <c>WithWebHostBuilder(telemetry.ConfigureApi)</c>, then read <see cref="Logs"/> and <see cref="Spans"/>.
/// </summary>
public class TelemetryCapture
{
    /// <summary>
    /// The distro only traces when it has an exporter, so give it one that reaches nothing.
    /// Nothing listens on port 1, so each export fails at once.
    /// </summary>
    private const string UnreachableOtlpEndpoint = "http://localhost:1";

    private readonly LockedList<Activity> _spans = [];

    public FakeLogCollector Logs { get; } = new();

    /// <summary>The spans finished so far, in the order they finished.</summary>
    public IReadOnlyList<Activity> Spans => _spans.Snapshot();

    public void ConfigureApi(IWebHostBuilder builder)
    {
        builder.UseSetting(TelemetryExporters.OtlpEndpointSetting, UnreachableOtlpEndpoint);
        builder.UseSetting(TelemetryExporters.AzureMonitorSetting, "");
        builder.ConfigureTestServices(services =>
        {
            services.AddLogging(logging => logging
                .AddProvider(new FakeLoggerProvider(Logs))
                // Leave out the exporter's own logs about failing to reach the endpoint.
                .AddFilter<FakeLoggerProvider>((category, _) => category?.Contains("OpenTelemetry") != true));
            services.ConfigureOpenTelemetryTracerProvider(tracing => tracing
                // Keep every trace, whatever the app's sampling.
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(_spans));
        });
    }

    /// <summary>
    /// A request's span can finish just after the client has its response, so wait for it.
    /// </summary>
    public async Task<Activity> WaitForSpanAsync(Func<Activity, bool> match)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (Spans.FirstOrDefault(match) is { } span) return span;
            await Task.Delay(20);
        }

        throw new TimeoutException(
            $"No matching span. Spans: {string.Join(", ", Spans.Select(span => span.DisplayName))}");
    }

    /// <summary>The exporter adds spans while a test reads them, so both lock.</summary>
    private class LockedList<T> : Collection<T>
    {
        private readonly Lock _lock = new();

        protected override void InsertItem(int index, T item)
        {
            lock (_lock) base.InsertItem(index, item);
        }

        public IReadOnlyList<T> Snapshot()
        {
            lock (_lock) return this.ToList();
        }
    }
}
