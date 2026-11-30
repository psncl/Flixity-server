# Design

## Context

`IMovieSiteIdClient.FindSiteIdsAsync` returns an empty dictionary both when Wikidata fails and when it knows none of the IMDb IDs, so a caller can't tell the two apart. The search handler doesn't need to: either way it saves the Movies with search links. The backfill does need to, so that it can report a failure.

The client sends its SPARQL query in the URL of a GET request, retries once, and allows 10 seconds per attempt. `src/Program.cs` builds the app and then calls `app.Run()`.

## Goals / Non-Goals

**Goals:** a safe, repeatable command for occasional use; no change to how searches behave.

**Non-Goals:** running on a schedule; refreshing ratings or stored IDs; recording when each Movie was last checked; running against the deployed database, which `deploy-to-azure` covers.

## Decisions

- **The client returns null on failure.** `FindSiteIdsAsync` becomes `Task<IReadOnlyDictionary<string, MovieSiteIds>?>`: null means Wikidata failed, and an empty dictionary means it answered with nothing. The search handler uses `?? empty`, so searches are unchanged. A result record with a `Failed` flag was considered, but nullable is enough for one bit of information and keeps the call sites short.
- **A command in the same app, not a new project or an endpoint.** `Program.cs` checks for `backfill-site-ids` in `args` after `builder.Build()` and before `app.Run()`, runs the command in a DI scope, and returns its exit code. It reuses the configuration, user secrets, database and Wikidata client without starting the web server. An endpoint would have needed securing, and an admin UI is out of scope. A separate console project would have duplicated the service setup.
- **The command is a class resolved from DI.** `SiteIdBackfill.RunAsync` returns a report (checked, updated, failed), and the `Program.cs` check only prints it and picks the exit code. Integration tests can then call it through the existing `ApiFactory`, with the fake `IMovieSiteIdClient` and the Testcontainers database.
- **Which Movies:** every Movie where any of the four site ID columns is null, ordered by `Id` so runs are predictable. There is no "last checked" column: re-checking films Wikidata never knows costs one cheap query per batch at this app's size.
- **Fill only nulls, in code.** For each Movie in a batch, set a column only if it is null and Wikidata returned a value. EF Core's change tracking then updates only those columns. The batch is saved with one `SaveChangesAsync`. If a search adds Movies at the same moment, nothing conflicts: the command only touches existing rows and only null columns.
- **Batches of 50, sent one after another.** That keeps the GET URL around 1–2 KB, well inside URL limits, and stays far below Wikidata's limit of 5 parallel queries per IP. 50 is a constant. A setting would add configuration with no use for it yet.
- **Stop at the first failed batch.** Batches already saved stay saved. Running the command again redoes only what is still missing, so stopping is safe and simpler than continuing past a failure. Exit code 1 on failure, 0 otherwise.
- **The same retry and timeout as searches.** One retry and 10 seconds per attempt are short for a command, but a rerun costs nothing, so the existing client settings are reused unchanged.
- **Output through the console, not the logger.** The command prints one line per batch and a summary, because someone is watching it run. The client's own failure warnings still go to the log.

## Risks / Trade-offs

- [A Wikidata edit gives a Movie a wrong ID, which the command then fills in] → the same risk as during a search. `MovieLinks` escapes IDs, so a bad ID can only point to a wrong page on the same site, never somewhere else.
- [Changing the client's return type touches the search handler and its tests] → a one-line change in the handler; existing tests are adjusted to the nullable result.
- [The command runs against whichever database the configuration points to] → it uses the same connection string as the app, from user secrets locally. The README says so.

## Migration Plan

No schema change. To fill in Movies saved before this change, run the command once after building it.
