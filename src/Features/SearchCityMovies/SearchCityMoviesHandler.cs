using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using server.Common.Database;

namespace server.Features.Movies;

public class SearchCityMoviesHandler
{
    private static readonly IReadOnlyDictionary<string, MovieSiteIds> NoSiteIds =
        new Dictionary<string, MovieSiteIds>();

    public static async Task<Results<Ok<SearchCityMoviesResponse>, ProblemHttpResult>> Handle(
        [FromRoute, Range(1, int.MaxValue)] int geoNamesId,
        HttpContext context, CityMovieStore store, CitySearchLocks locks, UncachedSearchLimiter limiter,
        ICityGeocoder geocoder, IMovieInfoLlmClient llmClient, CityMovieFinder finder,
        IMovieSiteIdClient siteIdClient, IOptions<LlmOptions> llmOptions, ILogger<SearchCityMoviesHandler> logger,
        CancellationToken cancellationToken)
    {
        var search = new SearchEvent(geoNamesId);
        var start = Stopwatch.GetTimestamp();
        try
        {
            return await SearchAsync(geoNamesId, search, context, store, locks, limiter, geocoder, llmClient, finder,
                siteIdClient, logger, cancellationToken);
        }
        // The client left, for example by closing the page. Not a failure, so it isn't counted as "error".
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            search.Outcome = SearchEvent.Cancelled;
            throw;
        }
        finally
        {
            // Also when another exception ends the search: then the outcome is still "error".
            search.Log(logger, llmOptions.Value, Stopwatch.GetElapsedTime(start));
        }
    }

    private static async Task<Results<Ok<SearchCityMoviesResponse>, ProblemHttpResult>> SearchAsync(
        int geoNamesId, SearchEvent search, HttpContext context, CityMovieStore store, CitySearchLocks locks,
        UncachedSearchLimiter limiter, ICityGeocoder geocoder, IMovieInfoLlmClient llmClient,
        CityMovieFinder finder, IMovieSiteIdClient siteIdClient, ILogger logger,
        CancellationToken cancellationToken)
    {
        if (await store.GetAsync(geoNamesId, cancellationToken) is { } cached)
        {
            search.Outcome = SearchEvent.Cached;
            return TypedResults.Ok(cached);
        }

        using var cityLock = await locks.AcquireAsync(geoNamesId, cancellationToken);

        // Another search may have finished while this one waited for the lock.
        // This search then returns what that one saved, which to this search is a saved result.
        if (await store.GetAsync(geoNamesId, cancellationToken) is { } completed)
        {
            search.Outcome = SearchEvent.Cached;
            return TypedResults.Ok(completed);
        }

        if (cityLock.OutcomeWhileWaiting is { } waitedFor)
        {
            search.Outcome = SearchEvent.OutcomeOf(waitedFor);
            return ToResult(waitedFor);
        }

        if (!limiter.TryAcquire(context.Connection.RemoteIpAddress, out var retryAfter))
        {
            search.Outcome = SearchEvent.RateLimited;
            context.Response.Headers.RetryAfter =
                Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests,
                title: "Too many searches of new cities. Try again later.");
        }

        var outcome = await GenerateAsync(geoNamesId, search, store, geocoder, llmClient, finder, siteIdClient,
            logger, cancellationToken);
        if (outcome is not null)
        {
            search.Outcome = SearchEvent.OutcomeOf(outcome);
            cityLock.Share(outcome);
            return ToResult(outcome);
        }

        // Read it back, so that first and repeat searches return exactly the same.
        var saved = (await store.GetAsync(geoNamesId, cancellationToken))!;
        // Set only now: if the read-back fails, the client gets a 500 and the outcome stays "error".
        search.Outcome = search.MoviesSaved == 0 ? SearchEvent.Empty : SearchEvent.Saved;
        return TypedResults.Ok(saved);
    }

    /// <returns>Null if the result was saved.</returns>
    private static async Task<UnsavedOutcome?> GenerateAsync(int geoNamesId, SearchEvent search, CityMovieStore store,
        ICityGeocoder geocoder, IMovieInfoLlmClient llmClient, CityMovieFinder finder,
        IMovieSiteIdClient siteIdClient, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            var city = await store.GetCityAsync(geoNamesId, cancellationToken) ??
                       await geocoder.GetByIdAsync(geoNamesId, cancellationToken);
            if (city is null) return new UnsavedOutcome(StatusCodes.Status404NotFound);

            search.LlmAsked = true;
            var suggestions = await llmClient.GetMoviesFilmedInAsync(city, cancellationToken);
            search.MoviesSuggested = suggestions.Count;
            var found = await finder.FindAsync(suggestions, cancellationToken);

            // Only new Movies: stored ones keep the site IDs saved with them. Null means Wikidata failed, which
            // only means search links, so the result is still complete and is treated as no IDs.
            var imdbIds = found.Movies.Select(f => f.Movie.ImdbId).ToList();
            var stored = await store.GetMoviesAsync(imdbIds, cancellationToken);
            var siteIds = await siteIdClient.FindSiteIdsAsync(
                imdbIds.Where(id => !stored.ContainsKey(id)).ToList(), cancellationToken) ?? NoSiteIds;

            // Saved results are permanent, so an incomplete one must not be saved.
            if (found.Partial)
                return new UnsavedOutcome(StatusCodes.Status200OK,
                    PartialResponse(city, found.Movies, stored, siteIds));

            await store.SaveAsync(city, found.Movies, siteIds, cancellationToken);
            search.MoviesSaved = found.Movies.Count;
            return null;
        }
        catch (Exception ex) when (ex is GeocoderUnavailableException or LlmUnavailableException)
        {
            logger.LogError(ex, "Movie search failed for City {GeoNamesId}", geoNamesId);
            return new UnsavedOutcome(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static Results<Ok<SearchCityMoviesResponse>, ProblemHttpResult> ToResult(UnsavedOutcome outcome)
    {
        if (outcome.Partial is not null) return TypedResults.Ok(outcome.Partial);

        return TypedResults.Problem(statusCode: outcome.StatusCode,
            title: outcome.StatusCode == StatusCodes.Status404NotFound
                ? "City not found."
                : "Movie search is temporarily unavailable.");
    }

    /// <summary>Shows each Movie as it is or would be stored, so its links match a later complete result.</summary>
    private static SearchCityMoviesResponse PartialResponse(CityInfo city, IReadOnlyList<FoundMovie> found,
        IReadOnlyDictionary<string, Movie> stored, IReadOnlyDictionary<string, MovieSiteIds> siteIds)
    {
        var now = DateTimeOffset.UtcNow;
        return new SearchCityMoviesResponse(
            new SearchCityMoviesResponse.CityDetails(city.GeoNamesId, city.Name, city.Region, city.Country,
                city.CountryCode),
            Partial: true,
            found.Select(f => SearchCityMoviesResponse.MovieDetails.From(
                stored.GetValueOrDefault(f.Movie.ImdbId) ??
                CityMovieStore.NewMovie(f.Movie, siteIds.GetValueOrDefault(f.Movie.ImdbId), now),
                f.Blurb)).ToList());
    }
}
