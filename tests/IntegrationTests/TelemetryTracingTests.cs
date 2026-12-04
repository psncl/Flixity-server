using System.Diagnostics;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using server.Common.Api;

namespace IntegrationTests;

/// <summary>What a request's trace contains.</summary>
[Collection(DatabaseCollection.Name)]
public class TelemetryTracingTests(DatabaseFixture database) : IAsyncLifetime
{
    private const int CityId = 900_000_001;

    private readonly TelemetryCapture _telemetry = new();
    private readonly IMovieInfoLlmClient _llm = Substitute.For<IMovieInfoLlmClient>();
    private readonly IMovieInfoClient _movies = Substitute.For<IMovieInfoClient>();
    private readonly IMovieSiteIdClient _siteIds = Substitute.For<IMovieSiteIdClient>();
    private ApiFactory _factory = null!;
    private WebApplicationFactory<Program> _api = null!;

    public Task InitializeAsync()
    {
        _factory = new ApiFactory(database);
        _api = _factory.WithWebHostBuilder(builder =>
        {
            _telemetry.ConfigureApi(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(_llm);
                services.AddSingleton(_movies);
                services.AddSingleton(_siteIds);
            });
        });

        _factory.Geocoder.GetByIdAsync(default).ReturnsForAnyArgs(City(CityId));
        _llm.GetMoviesFilmedInAsync(default!).ReturnsForAnyArgs([new MovieSuggestion("A", 2000, "Blurb A")]);
        _movies.FindMovieAsync(default!, default).ReturnsForAnyArgs(Movie("A"));
        _siteIds.FindSiteIdsAsync(default!, default)
            .ReturnsForAnyArgs(new Dictionary<string, MovieSiteIds>());
        return Task.CompletedTask;
    }

    // Remove what the API saved, because other tests share the database.
    public async Task DisposeAsync()
    {
        await _api.DisposeAsync();
        await _factory.DisposeAsync();
        await using var db = database.CreateDbContext();
        await db.Cities.Where(city => city.GeoNamesId >= CityId).ExecuteDeleteAsync();
        await db.Movies.ExecuteDeleteAsync();
    }

    [Fact]
    public async Task SavedSearch_HasDatabaseSpansUnderTheRequest()
    {
        var client = _api.CreateClient();
        (await client.PostAsync($"/cities/{CityId}/search", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var firstRequest = await _telemetry.WaitForRequestSpanAsync($"/cities/{CityId}/search");

        var response = await client.PostAsync($"/cities/{CityId}/search", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _llm.ReceivedCalls().Should().HaveCount(1, "the second search returns the saved result");
        var request = await _telemetry.WaitForSpanAsync(span => span.Kind == ActivityKind.Server &&
            span.GetTagItem("url.path") as string == $"/cities/{CityId}/search" && span != firstRequest);
        _telemetry.Spans.Where(span => span.Source.Name == "Npgsql" && span.TraceId == request.TraceId)
            .Should().NotBeEmpty()
            .And.AllSatisfy(span =>
            {
                span.Kind.Should().Be(ActivityKind.Client);
                span.ParentSpanId.Should().Be(request.SpanId);
            });
    }

    private static CityInfo City(int id) => new(id, "Testville", null, "Testland", "TL");

    private static MovieInfo Movie(string title) =>
        new($"tt-{title}", title, 2000, "Director", $"Plot {title}", "https://poster.test/1.jpg");
}
