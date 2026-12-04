using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.OpenTelemetry;
using server.Common.Telemetry;

namespace UnitTests;

public class TelemetryExportersTests
{
    [Fact]
    public void NothingConfigured_ExportsNowhere()
    {
        var exporters = TelemetryExporters.Select(Configuration(otlp: null, azureMonitor: null));

        exporters.Should().Be(ExportTarget.None);
    }

    [Fact]
    public void BlankSettings_ExportNowhere()
    {
        var exporters = TelemetryExporters.Select(Configuration(otlp: " ", azureMonitor: ""));

        exporters.Should().Be(ExportTarget.None);
    }

    [Fact]
    public void OtlpEndpoint_ExportsOverOtlpOnly()
    {
        var exporters = TelemetryExporters.Select(Configuration(otlp: "http://localhost:4317", azureMonitor: null));

        exporters.Should().Be(ExportTarget.Otlp);
    }

    [Fact]
    public void AzureMonitorConnectionString_ExportsToAzureMonitorOnly()
    {
        var exporters = TelemetryExporters.Select(Configuration(otlp: null, azureMonitor: AzureConnectionString));

        exporters.Should().Be(ExportTarget.AzureMonitor);
    }

    [Fact]
    public void BothConfigured_ExportsToBoth()
    {
        var exporters = TelemetryExporters.Select(
            Configuration(otlp: "http://localhost:4317", azureMonitor: AzureConnectionString));

        exporters.Should().Be(ExportTarget.Otlp | ExportTarget.AzureMonitor);
    }

    private const string AzureConnectionString =
        "InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://ingest.test/";

    private static IConfiguration Configuration(string? otlp, string? azureMonitor) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [TelemetryExporters.OtlpEndpointSetting] = otlp,
                [TelemetryExporters.AzureMonitorSetting] = azureMonitor
            })
            .Build();
}
