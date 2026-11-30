using Microsoft.EntityFrameworkCore;
using server.Common.Database;

namespace server.Features.Movies;

/// <param name="Checked">Movies looked up in the batches that succeeded.</param>
/// <param name="Updated">Movies that gained at least one site ID.</param>
/// <param name="Failed">True if the ID source failed, so some Movies were not checked.</param>
public record SiteIdBackfillReport(int Checked, int Updated, bool Failed);

/// <summary>
/// Looks up site IDs again for stored Movies missing any, and fills in only the missing ones. Run by hand with
/// the backfill-site-ids command, for Movies saved while Wikidata was down or before it gained an ID.
/// </summary>
public class SiteIdBackfill(AppDbContext db, IMovieSiteIdClient siteIdClient)
{
    /// <summary>Keeps the GET URL to Wikidata around 1–2 KB.</summary>
    public const int BatchSize = 50;

    /// <param name="output">Gets one line per batch, for whoever is watching the command.</param>
    /// <param name="cancellationToken">Stops between or during batches. Saved batches stay saved.</param>
    public async Task<SiteIdBackfillReport> RunAsync(TextWriter output, CancellationToken cancellationToken = default)
    {
        int checkedCount = 0, updatedCount = 0, lastId = 0;

        for (var batchNumber = 1;; batchNumber++)
        {
            // "After the last Id" rather than Skip: filled Movies drop out of the filter, so an offset
            // would jump past Movies that were never checked.
            var batch = await db.Movies
                .Where(movie => movie.Id > lastId && (movie.RottenTomatoesId == null ||
                                                      movie.MetacriticId == null ||
                                                      movie.LetterboxdId == null ||
                                                      movie.MubiId == null))
                .OrderBy(movie => movie.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0) break;
            lastId = batch[^1].Id;

            var found = await siteIdClient.FindSiteIdsAsync(
                batch.Select(movie => movie.ImdbId).ToList(), cancellationToken);
            if (found is null)
            {
                await output.WriteLineAsync($"Batch {batchNumber}: Wikidata failed, so stopping here.");
                return new SiteIdBackfillReport(checkedCount, updatedCount, Failed: true);
            }

            // Count is evaluated straight away, filling in the tracked Movies as it goes.
            var updatedInBatch = batch.Count(movie =>
                found.TryGetValue(movie.ImdbId, out var ids) && FillMissing(movie, ids));
            // Change tracking sends only the columns that changed, so nothing else is touched.
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear(); // Saved Movies aren't needed again, so don't keep them in memory.

            checkedCount += batch.Count;
            updatedCount += updatedInBatch;
            await output.WriteLineAsync(
                $"Batch {batchNumber}: checked {batch.Count} Movies, updated {updatedInBatch}.");
        }

        return new SiteIdBackfillReport(checkedCount, updatedCount, Failed: false);
    }

    /// <summary>Sets each missing ID that the source has. A stored ID is never changed.</summary>
    /// <returns>True if any ID was filled in.</returns>
    private static bool FillMissing(Movie movie, MovieSiteIds ids)
    {
        var before = (movie.RottenTomatoesId, movie.MetacriticId, movie.LetterboxdId, movie.MubiId);

        movie.RottenTomatoesId ??= ids.RottenTomatoesId;
        movie.MetacriticId ??= ids.MetacriticId;
        movie.LetterboxdId ??= ids.LetterboxdId;
        movie.MubiId ??= ids.MubiId;

        return before != (movie.RottenTomatoesId, movie.MetacriticId, movie.LetterboxdId, movie.MubiId);
    }
}
