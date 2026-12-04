using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using server.Common.Telemetry;

namespace IntegrationTests;

/// <summary>
/// Collects the API's logs, finished trace spans and metrics in memory. Add it with
/// <c>WithWebHostBuilder(telemetry.ConfigureApi)</c>, then read <see cref="Logs"/> and <see cref="Spans"/>,
/// or <see cref="AllText"/> to search everything recorded.
/// </summary>
public class TelemetryCapture
{
    /// <summary>
    /// The distro only traces when it has an exporter, so give it one that reaches nothing.
    /// Nothing listens on port 1, so each export fails at once.
    /// </summary>
    private const string UnreachableOtlpEndpoint = "http://localhost:1";

    private readonly LockedList<Activity> _spans = [];
    private readonly LockedList<MetricSnapshot> _metrics = [];

    public FakeLogCollector Logs { get; } = new();

    /// <summary>The spans finished so far, in the order they finished.</summary>
    public IReadOnlyList<Activity> Spans => _spans.Snapshot();

    public void ConfigureApi(IWebHostBuilder builder)
    {
        builder.UseSetting(TelemetryExporters.OtlpEndpointSetting, UnreachableOtlpEndpoint);
        // Milliseconds. The exporter retries a refused connection until this runs out, and each test's API
        // waits for that when it stops. The default, 10 seconds, made every test about 2 seconds slower.
        builder.UseSetting("OTEL_EXPORTER_OTLP_TIMEOUT", "100");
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
            services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddInMemoryExporter(_metrics));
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

    public Task<Activity> WaitForRequestSpanAsync(string path) => WaitForSpanAsync(span =>
        span.Kind == ActivityKind.Server && span.GetTagItem("url.path") as string == path);

    /// <summary>
    /// Every text and value recorded so far, from logs, spans and metrics, for checking that something
    /// was never recorded. Metrics are only exported periodically, so this exports them first.
    /// </summary>
    public IReadOnlyList<string> AllText(IServiceProvider apiServices)
    {
        apiServices.GetRequiredService<MeterProvider>().ForceFlush();
        var texts = new List<string>();

        foreach (var log in Logs.GetSnapshot())
        {
            texts.Add(log.Message);
            if (log.Exception is not null) texts.Add(log.Exception.ToString());
            texts.AddRange(log.StructuredState?.Select(pair => $"{pair.Key}={pair.Value}") ?? []);
            texts.AddRange(log.Scopes.Select(Describe));
        }

        foreach (var span in Spans)
        {
            texts.Add(span.DisplayName);
            texts.Add(span.StatusDescription ?? "");
            texts.AddRange(span.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"));
            texts.AddRange(span.Baggage.Select(item => $"{item.Key}={item.Value}"));
            foreach (var spanEvent in span.Events)
            {
                texts.Add(spanEvent.Name);
                texts.AddRange(spanEvent.Tags.Select(tag => $"{tag.Key}={tag.Value}"));
            }
        }

        foreach (var metric in _metrics.Snapshot())
        foreach (var point in metric.MetricPoints)
        foreach (var tag in point.Tags)
            texts.Add($"{metric.Name} {tag.Key}={tag.Value}");

        return texts;
    }

    /// <summary>Scopes are often lists of key-value pairs, whose ToString doesn't show every value.</summary>
    private static string Describe(object? scope) => scope is IEnumerable<KeyValuePair<string, object?>> pairs
        ? string.Join(", ", pairs.Select(pair => $"{pair.Key}={pair.Value}"))
        : scope?.ToString() ?? "";

    /// <summary>The exporters add items while a test reads them, so both lock.</summary>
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
