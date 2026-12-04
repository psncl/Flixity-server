# Cinema Location

Backend for an app that lists movies by shooting location (city), for travel inspiration. See `Requirements.md` for features, `Entities.md` for the data model and `GLOSSARY.md` for domain terms. `Notes.md` holds the author's learning notes and tradeoffs.

The owner is a junior .NET developer building this to learn. Explain non-obvious choices briefly.

## Stack

- .NET 10 ASP.NET Core minimal API (`src/server.csproj`), OpenAPI + Scalar for docs
- `Microsoft.Extensions.AI` (`IChatClient`) to get movies for a City; provider and model set in `appsettings.json` (OpenAI `gpt-6-luna`)
- OMDb API for movie metadata and ratings, and to verify that suggested movies exist
- Wikidata SPARQL (no key; User-Agent in `appsettings.json`) for movies' Rotten Tomatoes, Metacritic, Letterboxd and MUBI IDs
- Secrets via ASP.NET Core user secrets
- Postgres with EF Core (Npgsql provider 10.0.x; 11.x needs .NET 11); local setup in `README.md`
- Open-Meteo geocoding to identify Cities; built-in `AddValidation()` and ProblemDetails
- `Microsoft.OpenTelemetry` for logs, traces and metrics, sent over OTLP (Aspire dashboard locally) and/or to Azure Monitor, each only when configured
- Tests: xUnit, FluentAssertions, NSubstitute; Testcontainers for integration tests (needs Docker)

Planned, not yet in code (see `openspec/changes/`):

- Running migrations as a deploy step
- Azure App Service hosting

## Planning

Plans live in `openspec/`: current behaviour in `specs/`, planned changes in `changes/`, finished ones in `changes/archive/`. `add-city-lookup`, `add-city-movie-search`, `add-movie-links-and-ratings`, `tighten-omdb-matching`, `backfill-site-ids` and `add-observability` are done. Build `deploy-to-azure` next. It has a proposal and design only, so write its specs and tasks (as applicable) before building.

## Structure

Vertical slice architecture: code is grouped by feature under `src/Features/`, shared abstractions in `src/Common/Api/`.

- `SearchCities`, `GetFeaturedCities`, `SearchCityMovies`: endpoints, each with a handler
- `GeocodeOpenMeteo`: geocoder client (`ICityGeocoder`)
- Database model, seed data and migrations: `src/Common/Database/`
- Telemetry destinations: `src/Common/Telemetry/`; the search event: `SearchCityMovies/SearchEvent.cs`
- `SearchMoviesLlm`: LLM client (`IMovieInfoLlmClient`)
- `SearchMoviesOmdb`: OMDb client (`IMovieInfoClient`)
- `LookupSiteIdsWikidata`: Wikidata client (`IMovieSiteIdClient`); returns null on failure instead of throwing, which searches treat as no IDs
- `BackfillSiteIds`: the `backfill-site-ids` command (`SiteIdBackfill`, run from `src/Program.cs` instead of the web server), which fills in Movies' missing site IDs
- Endpoints are registered in `src/Endpoints.cs`; services in `src/ConfigureServices.cs`
- Tests: `tests/UnitTests`, `tests/IntegrationTests`

## Current state

- City movie search in place: GeoNames ID -> saved result, or LLM suggests movies with blurbs -> OMDb verifies and fills in metadata and ratings -> Wikidata finds site IDs for new Movies -> saved permanently and returned with five links each. Partial results are not saved.
- City lookup in place: suggestions from Open-Meteo, featured Cities from Postgres.
- Observability in place: requests, outbound HTTP, database (Npgsql) and LLM calls are traced, LLM calls with token counts. Every City search logs one search event (fields in `README.md`). IP addresses, API keys and LLM prompts and responses are kept out, with integration tests. Failures are logged at the levels in the spec's severity table.
- Not started: deployment, frontend.

## Commands

- Build: `dotnet build src/server.sln`
- Test: `dotnet test tests/UnitTests`, `dotnet test tests/IntegrationTests`
- Fill in missing site IDs: `dotnet run --project src/server.csproj -- backfill-site-ids`
- New migration: `dotnet ef migrations add <Name> --project src/server.csproj --output-dir Common/Database/Migrations`

## Hooks

Scripts in `.claude/hooks/`, set up in `.claude/settings.json`:

- Stop: if C# changed, builds the solution and runs unit tests; a failure blocks finishing (up to 3 times)
- Edit/Write: archived OpenSpec changes are read-only, hand edits to migrations need approval, and secret-looking text is rejected (use user secrets)

Conventions that apply only to some folders are in `.claude/rules/`, and load when those files are touched: `tests.md` for `tests/`, `database.md` for `src/Common/Database/`.
