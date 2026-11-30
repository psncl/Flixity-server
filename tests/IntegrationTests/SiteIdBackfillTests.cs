using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using server.Common.Api;
using server.Common.Database;
using server.Features.Movies;

namespace IntegrationTests;

/// <summary>The backfill command against the test database, with a fake ID source.</summary>
[Collection(DatabaseCollection.Name)]
public class SiteIdBackfillTests : IAsyncLifetime
{
    private const int CityId = 900_000_301;
    private const int OtherCityId = 900_000_302;

    private readonly DatabaseFixture _database;
    private readonly FakeSiteIdSource _source = new();
    private readonly StringWriter _output = new();
    private readonly WebApplicationFactory<Program> _api;

    public SiteIdBackfillTests(DatabaseFixture database)
    {
        _database = database;
        _api = new ApiFactory(database).WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IMovieSiteIdClient>(_source)));
    }

    // The command looks at every stored Movie, so start with none.
    public Task InitializeAsync() => DeleteSavedDataAsync();

    public async Task DisposeAsync()
    {
        await _api.DisposeAsync();
        await DeleteSavedDataAsync();
    }

    [Fact]
    public async Task MovieSavedWithoutIds_GetsThem_AndSavedResultsShowDirectLinks()
    {
        await StoreAsync(Movie("tt1"), CityId, OtherCityId);
        _source.Knows("tt1", new MovieSiteIds("m/one", "movie/one", "one", "1"));

        (await RunAsync()).Should().Be(new SiteIdBackfillReport(Checked: 1, Updated: 1, Failed: false));

        // Saved results are read from the database, so every City with the Movie shows the new links.
        foreach (var cityId in new[] { CityId, OtherCityId })
            (await SavedResultAsync(cityId)).Movies.Single().Links.Should().OnlyContain(link => !link.IsSearch);
    }

    [Fact]
    public async Task IdAddedToSourceLater_IsFilledIn_AndStoredIdIsKept()
    {
        await StoreAsync(Movie("tt1", rottenTomatoes: "m/one"));
        _source.Knows("tt1", new MovieSiteIds("m/one", null, null, "1"));

        (await RunAsync()).Should().Be(new SiteIdBackfillReport(Checked: 1, Updated: 1, Failed: false));

        (await StoredAsync("tt1")).Should().BeEquivalentTo(new
            { RottenTomatoesId = "m/one", MetacriticId = (string?)null, LetterboxdId = (string?)null, MubiId = "1" });
    }

    [Fact]
    public async Task StoredIdDifferingFromSource_IsUnchanged()
    {
        await StoreAsync(Movie("tt1", rottenTomatoes: "m/old"));
        _source.Knows("tt1", new MovieSiteIds("m/new", null, null, null));

        (await RunAsync()).Should().Be(new SiteIdBackfillReport(Checked: 1, Updated: 0, Failed: false));

        (await StoredAsync("tt1")).RottenTomatoesId.Should().Be("m/old");
    }

    [Fact]
    public async Task MovieWithEveryId_IsNotLookedUp()
    {
        await StoreAsync(Movie("tt1", "m/one", "movie/one", "one", "1"));
        await StoreAsync(Movie("tt2"));

        (await RunAsync()).Checked.Should().Be(1);

        _source.Requests.Should().ContainSingle().Which.Should().Equal("tt2");
    }

    [Fact]
    public async Task MovieStillUnknown_IsCheckedButNotUpdated()
    {
        await StoreAsync(Movie("tt1"));
        var before = await StoredAsync("tt1");

        (await RunAsync()).Should().Be(new SiteIdBackfillReport(Checked: 1, Updated: 0, Failed: false));

        (await StoredAsync("tt1")).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task UpdatedMovie_KeepsItsRatingsAndMetadata()
    {
        await StoreAsync(Movie("tt1"));
        _source.Knows("tt1", new MovieSiteIds("m/one", "movie/one", "one", "1"));
        // Read back, so the comparison uses the values as Postgres stores them.
        var before = await StoredAsync("tt1");

        await RunAsync();

        (await StoredAsync("tt1")).Should().BeEquivalentTo(before, options => options
            .Excluding(movie => movie.RottenTomatoesId).Excluding(movie => movie.MetacriticId)
            .Excluding(movie => movie.LetterboxdId).Excluding(movie => movie.MubiId));
    }

    [Fact]
    public async Task ManyMovies_AreLookedUp50AtATime_InIdOrder_OneAfterAnother()
    {
        var imdbIds = await StoreManyAsync(120);

        (await RunAsync()).Should().Be(new SiteIdBackfillReport(Checked: 120, Updated: 120, Failed: false));

        _source.Requests.Select(request => request.Count).Should().Equal(50, 50, 20);
        _source.Requests.SelectMany(request => request).Should().Equal(imdbIds);
        _source.MaxConcurrent.Should().Be(1);
        _output.ToString().Should().Contain("Batch 3: checked 20 Movies, updated 20.");
    }

    [Fact]
    public async Task SourceUnavailable_StopsAndKeepsEarlierBatches_AndRunningAgainFinishes()
    {
        var imdbIds = await StoreManyAsync(120);
        _source.FailOnRequest = 2;

        (await RunAsync()).Should().Be(new SiteIdBackfillReport(Checked: 50, Updated: 50, Failed: true));

        _source.Requests.Should().HaveCount(2, "the command stops at the failed batch");
        _output.ToString().Should().Contain("Batch 2: Wikidata failed");
        await using (var db = _database.CreateDbContext())
            (await db.Movies.CountAsync(movie => movie.MubiId != null)).Should().Be(50);

        _source.FailOnRequest = null;
        (await RunAsync()).Should().Be(new SiteIdBackfillReport(Checked: 70, Updated: 70, Failed: false));

        await using (var db = _database.CreateDbContext())
            (await db.Movies.Where(movie => movie.MubiId != null).Select(movie => movie.ImdbId).ToListAsync())
                .Should().BeEquivalentTo(imdbIds);
    }

    [Fact]
    public async Task NothingToFillIn_SendsNoRequest()
    {
        await StoreAsync(Movie("tt1", "m/one", "movie/one", "one", "1"));

        (await RunAsync()).Should().Be(new SiteIdBackfillReport(Checked: 0, Updated: 0, Failed: false));

        _source.Requests.Should().BeEmpty();
    }

    private async Task<SiteIdBackfillReport> RunAsync()
    {
        using var scope = _api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SiteIdBackfill>().RunAsync(_output);
    }

    /// <summary>A completed search's result, which the API reads from the database without calling any service.</summary>
    private async Task<SearchCityMoviesResponse> SavedResultAsync(int cityId)
    {
        var response = await _api.CreateClient().PostAsync($"/cities/{cityId}/search", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<SearchCityMoviesResponse>())!;
    }

    private static Movie Movie(string imdbId, string? rottenTomatoes = null, string? metacritic = null,
        string? letterboxd = null, string? mubi = null) => new()
    {
        ImdbId = imdbId, Title = $"Movie {imdbId}", Year = 2000, Director = "Director", Plot = "Plot",
        PosterUrl = "https://example.test/poster.jpg", ImdbRating = 7.5m, Metascore = 70,
        FetchedAt = DateTimeOffset.UtcNow, RottenTomatoesId = rottenTomatoes, MetacriticId = metacritic,
        LetterboxdId = letterboxd, MubiId = mubi,
    };

    /// <summary>Stores the Movie, as the completed result of each City given.</summary>
    private async Task StoreAsync(Movie movie, params int[] cityIds)
    {
        await using var db = _database.CreateDbContext();
        db.Movies.Add(movie);
        foreach (var cityId in cityIds)
        {
            var city = new City
            {
                GeoNamesId = cityId, Name = "City", Country = "Country", CountryCode = "CC",
                GeneratedAt = DateTimeOffset.UtcNow
            };
            db.FilmingLocations.Add(new FilmingLocation { City = city, Movie = movie, Blurb = "Blurb", Position = 0 });
        }

        await db.SaveChangesAsync();
    }

    /// <summary>Stores Movies with no site IDs, for which the source knows all four.</summary>
    /// <returns>Their IMDb IDs, in Id order.</returns>
    private async Task<List<string>> StoreManyAsync(int count)
    {
        await using var db = _database.CreateDbContext();
        foreach (var number in Enumerable.Range(1, count))
        {
            db.Movies.Add(Movie($"tt{number}"));
            _source.Knows($"tt{number}",
                new MovieSiteIds($"m/{number}", $"movie/{number}", $"film-{number}", $"{number}"));
        }

        await db.SaveChangesAsync();
        return await db.Movies.OrderBy(movie => movie.Id).Select(movie => movie.ImdbId).ToListAsync();
    }

    private async Task<Movie> StoredAsync(string imdbId)
    {
        await using var db = _database.CreateDbContext();
        return await db.Movies.AsNoTracking().SingleAsync(movie => movie.ImdbId == imdbId);
    }

    private async Task DeleteSavedDataAsync()
    {
        await using var db = _database.CreateDbContext();
        await db.Cities.Where(city => city.GeoNamesId == CityId || city.GeoNamesId == OtherCityId)
            .ExecuteDeleteAsync();
        await db.Movies.ExecuteDeleteAsync();
    }

    /// <summary>Knows the site IDs it is given, records each request, and can fail one of them.</summary>
    private class FakeSiteIdSource : IMovieSiteIdClient
    {
        private readonly Dictionary<string, MovieSiteIds> _known = [];
        private int _running;

        public List<IReadOnlyCollection<string>> Requests { get; } = [];

        /// <summary>The most requests that were running at the same time.</summary>
        public int MaxConcurrent { get; private set; }

        /// <summary>The number of the request, counting from 1, that fails as Wikidata would: with null.</summary>
        public int? FailOnRequest { get; set; }

        public void Knows(string imdbId, MovieSiteIds ids) => _known[imdbId] = ids;

        public async Task<IReadOnlyDictionary<string, MovieSiteIds>?> FindSiteIdsAsync(
            IReadOnlyCollection<string> imdbIds, CancellationToken cancellationToken = default)
        {
            lock (Requests) Requests.Add(imdbIds.ToList());
            var running = Interlocked.Increment(ref _running);
            MaxConcurrent = Math.Max(MaxConcurrent, running);
            try
            {
                // Gives an overlapping request the chance to start, if the command sent one.
                await Task.Delay(10, cancellationToken);
                if (Requests.Count == FailOnRequest) return null;
                return _known.Where(known => imdbIds.Contains(known.Key))
                    .ToDictionary(known => known.Key, known => known.Value);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}
