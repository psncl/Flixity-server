using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using server.Common.Api;
using server.Features.Movies;

namespace IntegrationTests;

/// <summary>What must never appear in logs, traces or metrics.</summary>
[Collection(DatabaseCollection.Name)]
public class TelemetryPrivacyTests(DatabaseFixture database) : IAsyncLifetime
{
    private const int CityId = 900_000_001;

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

    /// <summary>
    /// OpenTelemetry's ASP.NET Core instrumentation leaves out <c>client.address</c> by default, and the
    /// Azure Monitor exporter only sends an IP taken from that tag, so the app needs no code for this.
    /// This test catches a library update that starts recording it.
    /// </summary>
    [Theory]
    [InlineData("203.0.113.77", false)]
    [InlineData("203.0.113.77", true)]
    [InlineData("2001:db8:77::1", true)]
    public async Task ClientIp_IsNotRecorded(string ip, bool rateLimited)
    {
        var address = IPAddress.Parse(ip);
        _factory.Geocoder.GetByIdAsync(default).ReturnsForAnyArgs((CityInfo?)null);
        if (rateLimited) UseAllPermits(address);

        var status = await SearchFromAsync(address);

        status.Should().Be(rateLimited ? HttpStatusCode.TooManyRequests : HttpStatusCode.NotFound);
        await _telemetry.WaitForRequestSpanAsync($"/cities/{CityId}/search");
        _telemetry.AllText(_api.Services).Should().NotContain(text => text.Contains(ip));
    }

    private void UseAllPermits(IPAddress address)
    {
        var limiter = _api.Services.GetRequiredService<UncachedSearchLimiter>();
        while (limiter.TryAcquire(address, out _)) { }
    }

    /// <summary>
    /// Sets the IP address before the request reaches the app, as a real connection does, so that it is
    /// already there when the request's span starts.
    /// </summary>
    private async Task<HttpStatusCode> SearchFromAsync(IPAddress address)
    {
        var context = await _api.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = address;
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = $"/cities/{CityId}/search";
        });
        return (HttpStatusCode)context.Response.StatusCode;
    }
}
