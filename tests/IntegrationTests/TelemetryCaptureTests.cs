using System.Diagnostics;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using server.Common.Api;

namespace IntegrationTests;

/// <summary>Checks the test helper itself, which later telemetry tests rely on.</summary>
[Collection(DatabaseCollection.Name)]
public class TelemetryCaptureTests(DatabaseFixture database) : IAsyncLifetime
{
    private readonly TelemetryCapture _telemetry = new();
    private ApiFactory _factory = null!;
    private WebApplicationFactory<Program> _api = null!;

    public Task InitializeAsync()
    {
        _factory = new ApiFactory(database);
        _api = _factory.WithWebHostBuilder(_telemetry.ConfigureApi);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _api.DisposeAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Request_ProducesARequestSpan()
    {
        var response = await _api.CreateClient().GetAsync("/cities/featured");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var span = await _telemetry.WaitForSpanAsync(span =>
            span.Kind == ActivityKind.Server && span.GetTagItem("url.path") as string == "/cities/featured");
        span.GetTagItem("http.response.status_code").Should().Be(200);
    }

    [Fact]
    public async Task LoggedError_IsCaptured()
    {
        _factory.Geocoder.SearchAsync(default!, default!, default)
            .ThrowsAsyncForAnyArgs(new GeocoderUnavailableException("down"));

        var response = await _api.CreateClient().GetAsync("/cities?query=Paris");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        _telemetry.Logs.GetSnapshot().Should().Contain(log =>
            log.Level == LogLevel.Error && log.Message.Contains("geocoder is unavailable"));
    }
}
