using Microsoft.OpenTelemetry;

namespace server.Common.Telemetry;

public static class TelemetryExporters
{
    /// <summary>Local collector, e.g. the Aspire dashboard. A standard OpenTelemetry setting.</summary>
    public const string OtlpEndpointSetting = "OTEL_EXPORTER_OTLP_ENDPOINT";

    /// <summary>Application Insights. The setting Azure App Service uses.</summary>
    public const string AzureMonitorSetting = "APPLICATIONINSIGHTS_CONNECTION_STRING";

    /// <summary>
    /// Only the destinations that are configured, so that the app runs without any.
    /// Set explicitly because the distro detects Azure Monitor by itself, but not OTLP.
    /// </summary>
    public static ExportTarget Select(IConfiguration configuration)
    {
        var exporters = ExportTarget.None;
        if (!string.IsNullOrWhiteSpace(configuration[OtlpEndpointSetting])) exporters |= ExportTarget.Otlp;
        if (!string.IsNullOrWhiteSpace(configuration[AzureMonitorSetting])) exporters |= ExportTarget.AzureMonitor;
        return exporters;
    }
}
