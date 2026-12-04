using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;
using server.Common.Database;
using server.Common.Telemetry;

namespace IntegrationTests;

[Collection(DatabaseCollection.Name)]
public class TelemetryConfigurationTests(DatabaseFixture database) : IAsyncLifetime
{
    private const int CityId = 900_000_301;

    // Blank, so that a setting on the developer's machine can't change the test.
    private readonly WebApplicationFactory<Program> _api = new ApiFactory(database)
        .WithWebHostBuilder(builder => builder
            .UseSetting(TelemetryExporters.OtlpEndpointSetting, "")
            .UseSetting(TelemetryExporters.AzureMonitorSetting, ""));

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _api.DisposeAsync();
        await using var db = database.CreateDbContext();
        await db.Cities.Where(city => city.GeoNamesId == CityId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task WithoutTelemetrySettings_AppStarts_AndSavedSearchWorks()
    {
        await using (var db = database.CreateDbContext())
        {
            db.Cities.Add(new City
            {
                GeoNamesId = CityId, Name = "Testville", Country = "Testland", CountryCode = "TL",
                GeneratedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var response = await _api.CreateClient().PostAsync($"/cities/{CityId}/search", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Telemetry_IsNamedFlixityServer()
    {
        var telemetry = new TelemetryCapture();
        await using var api = new ApiFactory(database).WithWebHostBuilder(telemetry.ConfigureApi);

        // The resource describes the app, and is sent with every span, log and metric.
        var resource = api.Services.GetRequiredService<TracerProvider>().GetResource();

        resource.Attributes.Should().Contain(new KeyValuePair<string, object>("service.name", "flixity-server"));
    }
}
