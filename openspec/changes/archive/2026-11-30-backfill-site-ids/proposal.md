# Proposal

## Why

A Movie whose site IDs could not be found when it was first stored keeps search links forever. That happens when Wikidata fails during the search, and also when Wikidata gains an ID later, such as a film's new MUBI page. The owner wants a way to fill these in. Wikidata outages should be rare, so a command run by hand is enough, rather than a background job.

## What Changes

- Add a command, run as `dotnet run --project src/server.csproj -- backfill-site-ids`, that looks up site IDs again for every stored Movie missing at least one of its Rotten Tomatoes, Metacritic, Letterboxd or MUBI IDs.
- Fill in only the IDs that are missing. An ID that is already stored is never changed, even if Wikidata now has a different one.
- Report how many Movies were checked and updated, and say clearly when Wikidata failed, rather than reporting "0 updated". A failure exits with a non-zero code and changes nothing for the Movies it did not reach.
- The Wikidata client reports a failure instead of returning an empty result. Searches behave as before: a failure means search links, and the result is still complete.
- Ratings are still never refreshed. Saved results still never contact external services; a backfill only changes the links they show.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `movie-links-and-ratings`: missing site IDs can now be filled in by the command. This changes "Keep links and ratings from the first search" and "Keep searches working when site IDs cannot be found", and adds a requirement for the command.

## Impact

- New slice for the command, with a check for it in `src/Program.cs` before the web server starts.
- `IMovieSiteIdClient` and its Wikidata client: report failure. The search handler treats a failure as no IDs, as now.
- Wikidata: one request per batch of Movies, sent one after another.
- `README.md`: how to run the command. Running it against the deployed database is settled by `deploy-to-azure`.
- No schema change.
