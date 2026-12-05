# Flixity server

Backend for **Flixity**, an app for travel inspiration: pick a city and see the movies that were filmed there, each with a short note on where it was filmed and links to IMDb, Rotten Tomatoes, Metacritic, Letterboxd and MUBI.

Built with **.NET 10 minimal APIs**, **EF Core + PostgreSQL** and **Microsoft.Extensions.AI**, and tested with xUnit and Testcontainers.

## Features

- **City search**: type-ahead city suggestions from Open-Meteo geocoding, plus a curated list of featured UK and European cities stored in Postgres.
- **Movies by filming location**: an LLM suggests movies filmed in the city, each with a 2–3 line blurb about where it was filmed.
- **Checked against real data**: every suggestion is looked up on OMDb, and any that can't be matched to a real IMDb entry (with at least 1,000 votes) is dropped. OMDb also supplies the poster, director, plot and ratings.
- **Links to five movie sites**: Wikidata SPARQL supplies each movie's Rotten Tomatoes, Metacritic, Letterboxd and MUBI IDs, so the links go straight to the movie's page. If Wikidata is down, the API falls back to search links.
- **Each city is generated once**: the first search of a city is saved permanently, so later searches come from the database and cost nothing.
- **Cost protection**: per-client rate limiting only for searches that would call paid services, and a per-city lock so that searches of the same city at the same time share one LLM call.

## Tech stack

| Area | Technology |
| --- | --- |
| API | ASP.NET Core 10 minimal APIs, built-in validation, ProblemDetails, OpenAPI + Scalar |
| Data | PostgreSQL, EF Core 10 (Npgsql), code-first migrations |
| AI | `Microsoft.Extensions.AI` (`IChatClient`) with OpenAI, using structured JSON output |
| External APIs | OMDb, Wikidata SPARQL, Open-Meteo geocoding, called through typed `HttpClient` |
| Testing | xUnit, FluentAssertions, NSubstitute, Testcontainers (real Postgres in Docker) |
| Planning | Spec-driven changes with [OpenSpec](openspec/) (proposal → design → spec → tasks) |

## Architecture

The code follows a **vertical slice architecture**: each feature lives in its own folder under `src/Features/`, with its endpoint, handler and helpers together. Slices talk to external services only through small interfaces in `src/Common/Api/`, which keeps the providers swappable and lets the unit tests use fakes.

```mermaid
flowchart LR
    Client([Frontend / API client])

    subgraph API["ASP.NET Core minimal API"]
        direction TB
        E1["GET /cities/featured<br/>GetFeaturedCities"]
        E2["GET /cities<br/>SearchCities"]
        E3["POST /cities/{geoNamesId}/search<br/>SearchCityMovies"]
        Guard["CitySearchLocks<br/>UncachedSearchLimiter"]
        Finder["CityMovieFinder"]
        Store["CityMovieStore"]
    end

    subgraph Ports["Interfaces (Common/Api)"]
        I1[[ICityGeocoder]]
        I2[[IMovieInfoLlmClient]]
        I3[[IMovieInfoClient]]
        I4[[IMovieSiteIdClient]]
    end

    DB[(PostgreSQL<br/>EF Core)]
    OM[Open-Meteo]
    LLM[OpenAI via IChatClient]
    OMDB[OMDb API]
    WD[Wikidata SPARQL]

    Client --> E1 & E2 & E3
    E1 --> DB
    E2 --> I1
    E3 --> Guard --> I2
    E3 --> Finder --> I3
    E3 --> I1 & I4
    E3 --> Store --> DB
    I1 --> OM
    I2 --> LLM
    I3 --> OMDB
    I4 --> WD
```

### City movie search flow

```mermaid
sequenceDiagram
    actor C as Client
    participant H as SearchCityMovies
    participant DB as Postgres
    participant L as LLM
    participant O as OMDb
    participant W as Wikidata

    C->>H: POST /cities/{geoNamesId}/search
    H->>DB: Saved result for this city?
    alt Already searched
        DB-->>H: Movies
        H-->>C: 200 (no external calls)
    else First search
        H->>H: Wait for the city's lock, check the rate limit
        H->>L: Movies filmed in this city, with blurbs
        L-->>H: Up to 15 suggestions
        loop In batches of 5, until 10 are found
            H->>O: Look up title + year
            O-->>H: IMDb ID, metadata, ratings (or no match)
        end
        H->>W: Site IDs for new movies
        W-->>H: Rotten Tomatoes / Metacritic / Letterboxd / MUBI IDs
        alt All lookups succeeded
            H->>DB: Save city, movies, filming locations
            H-->>C: 200
        else Some lookups failed
            H-->>C: 200 with partial = true (not saved)
        end
    end
```

### Data model

```mermaid
erDiagram
    CITY ||--o{ FILMING_LOCATION : has
    MOVIE ||--o{ FILMING_LOCATION : "filmed at"
    CITY {
        int Id PK
        int GeoNamesId UK
        string Name
        string Country
        bool IsFeatured
        datetime GeneratedAt "null = never searched"
    }
    MOVIE {
        int Id PK
        string ImdbId UK
        string Title
        int Year
        decimal ImdbRating
        int Metascore
        string RottenTomatoesId
        string LetterboxdId
    }
    FILMING_LOCATION {
        int CityId PK, FK
        int MovieId PK, FK
        string Blurb
        int Position
    }
```

More detail is in [`Entities.md`](Entities.md), and the domain terms are in [`GLOSSARY.md`](GLOSSARY.md).

## Engineering highlights

- **Search is a POST, not a GET**: the first search of a city costs money and writes data, and crawlers and link prefetchers follow GETs.
- **Rate limiting inside the handler**: ASP.NET Core's rate-limiting middleware runs before the app knows whether a search is already saved. `UncachedSearchLimiter` limits only the searches that call paid services, and returns an accurate `Retry-After`.
- **One generation per city at a time**: `CitySearchLocks` uses per-city `SemaphoreSlim`s, so searches of the same city at the same time share one result instead of paying for several LLM calls.
- **Partial results aren't saved**: results are permanent, so if any OMDb lookup fails or the 30-second budget runs out, the client gets what was found, marked `partial`, and nothing is saved.
- **The LLM's answers are checked, not trusted**: suggestions are matched against OMDb on title, year and a minimum IMDb vote count, which filters out made-up and obscure entries.
- **Provider-agnostic AI**: the LLM client depends only on `IChatClient`. The provider and model come from configuration, which is validated at startup with `ValidateOnStart`.
- **Retries and timeouts in each client**: each external client handles its own failures. For example, the Wikidata client honours `Retry-After` on HTTP 429, and if Wikidata is down it returns no IDs instead of failing the search.
- **Consistent errors**: validation errors and failures return RFC 9457 ProblemDetails (400, 404, 429, 503).

## Roadmap

- Observability (logs, traces and metrics)
- Deployment to Azure App Service, with migrations run as a deploy step
- Frontend (masonry layout of movies per city)

## Local setup

You need the .NET SDK (10 or later), the .NET 10 and ASP.NET Core 10 runtimes, and Docker. Run these from the repository root.

1. Start Postgres and wait until it is ready:

   ```powershell
   docker compose up -d --wait
   ```

2. Store the connection string in user secrets. This password is for the local container only. The host is `127.0.0.1` because the container listens on IPv4 only (see `compose.yaml`); with `localhost`, Windows tries IPv6 first and each new connection waits about 2 seconds:

   ```powershell
   dotnet user-secrets set "ConnectionStrings:Database" "Host=127.0.0.1;Port=5433;Database=flixity;Username=flixity;Password=flixity-local" --project src/server.csproj
   ```

3. Store the API keys. City lookup works without them, but searching a new city needs both:

   ```powershell
   dotnet user-secrets set "OPENAI_API_KEY" "your-key" --project src/server.csproj
   dotnet user-secrets set "OMDB_API_KEY" "your-key" --project src/server.csproj
   ```

4. Install the EF Core tool and apply migrations:

   ```powershell
   dotnet tool restore
   dotnet ef database update --project src/server.csproj
   ```

5. Run the API:

   ```powershell
   dotnet run --project src/server.csproj --launch-profile https
   ```

6. Optional: view logs and traces in the Aspire dashboard, a local telemetry viewer. Start it in Docker. It shows the web page on port 18888 and receives telemetry on port 4317:

   ```powershell
   docker run --rm -d -p 18888:18888 -p 4317:18889 --name aspire-dashboard mcr.microsoft.com/dotnet/aspire-dashboard:latest
   ```

   Send the API's telemetry to it, then restart the API:

   ```powershell
   dotnet user-secrets set "OTEL_EXPORTER_OTLP_ENDPOINT" "http://localhost:4317" --project src/server.csproj
   ```

   The dashboard needs a sign-in token, which changes each time it starts. Find the `login?t=` link in its output, and open it with `0.0.0.0` replaced by `localhost`:

   ```powershell
   docker logs aspire-dashboard
   ```

   Make a request, such as `GET /cities/featured` in Scalar, and it appears under Traces and Structured logs. Stop the dashboard with `docker stop aspire-dashboard`; it keeps nothing. To stop sending telemetry, remove the setting with `dotnet user-secrets remove "OTEL_EXPORTER_OTLP_ENDPOINT" --project src/server.csproj`.

## Settings

`Llm:Provider` and `Llm:Model` in `src/appsettings.json` choose the LLM. `OpenAI` is the only provider so far. To add one, add its package and choose its `IChatClient` in `AddLlmClient` (`src/ConfigureServices.cs`).

`Wikidata:UserAgent` in `src/appsettings.json` is sent with each Wikidata request. Wikidata needs no key, but its [User-Agent policy](https://foundation.wikimedia.org/wiki/Policy:User-Agent_policy) asks for the app's name and a way to contact you, such as a URL or email. Without the setting, a default with no contact is used. Wikidata supplies each movie's Rotten Tomatoes, Metacritic, Letterboxd and MUBI IDs for its links. If it is unavailable, searches still work, with search links instead.

Two settings choose where logs and traces are sent. Each is used only when set, so without either the API runs normally and sends telemetry nowhere:

- `OTEL_EXPORTER_OTLP_ENDPOINT`: an OpenTelemetry (OTLP) receiver, such as the Aspire dashboard in step 6 of Local setup. If nothing is listening there, the API still answers normally. Only this shared setting turns OTLP on: a per-signal setting such as `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` on its own sends nothing.
- `APPLICATIONINSIGHTS_CONNECTION_STRING`: Azure Monitor (Application Insights), for production.

`OTEL_SERVICE_NAME` in `src/appsettings.json` names the API in telemetry (`flixity-server`).

`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` is for Azure App Service only. There, HTTPS ends at App Service's front end, which passes each request on over HTTP and names the client in the `X-Forwarded-For` and `X-Forwarded-Proto` headers. The setting turns on ASP.NET Core's built-in handling of these headers, so the rate limit counts each client instead of the proxy, and HTTPS requests aren't redirected again. It takes only the last address in `X-Forwarded-For`, which the front end adds itself, so a client can't choose its own address by sending the header. It trusts any machine that connects to the app, though, so never turn it on where clients can reach the API directly, such as locally: there anyone could send the header and escape the limit. `ForwardedHeadersTests` checks both cases.

The first search of a city costs money (one LLM call) and OMDb quota. Its result is saved permanently. To search a city again from scratch, delete its `FilmingLocations` and set its `GeneratedAt` to null.

## Filling in missing site IDs

A movie keeps search links for any site whose ID wasn't found when it was first saved, for example because Wikidata was down or didn't have the ID yet. To look them up again:

```powershell
dotnet run --project src/server.csproj -- backfill-site-ids
```

This runs a command instead of the web server. It checks every stored movie missing at least one site ID, 50 per Wikidata request, and saves only the IDs that were missing: stored IDs and ratings are never changed. Saved results show the new links straight away.

It uses the same connection string as the app, so it changes whichever database the configuration points to (the local one, from user secrets). If Wikidata fails, it stops with exit code 1 and keeps the batches already saved. Running it again is always safe.

## Telemetry

Each request's trace contains its calls to the geocoder, the LLM, OMDb, Wikidata and the database. The LLM call records the provider, the model and the input and output token counts.

Telemetry never contains client IP addresses, API keys, or the prompt and response of the LLM. Integration tests check this (`TelemetryPrivacyTests`, `TelemetryTracingTests`).

### Search event

Every request to `POST /cities/{geoNamesId}/search` logs one search event when it ends, at Information level. Its placeholders are fields you can filter and query, in the dashboard's Structured logs and in Application Insights. Two events captured by a test, a first search and a repeat:

```text
City search for 900000001 ended saved in 1322 ms. OpenAI gpt-6-luna suggested 3 Movies, 2 saved
City search for 900000001 ended cached in 83 ms
```

| Field | Meaning |
|---|---|
| `GeoNamesId` | The City searched |
| `Outcome` | How the search ended (below) |
| `DurationMs` | Time from the request reaching the search to its result |
| `LlmProvider`, `LlmModel` | The LLM asked, from `Llm:Provider` and `Llm:Model` |
| `MoviesSuggested` | Movies the LLM suggested |
| `MoviesSaved` | Movies saved; 0 when nothing was saved |

`LlmProvider` and `LlmModel` are there only when the search asked the LLM, even if the LLM then failed. `MoviesSuggested` and `MoviesSaved` are there only when the LLM answered; when it didn't, the event ends `OpenAI gpt-6-luna did not answer`.

| Outcome | Meaning |
|---|---|
| `saved` | First search; the result was saved |
| `cached` | A saved result was returned, including one saved by a simultaneous search of the same City |
| `partial` | Some lookups failed; the result was returned but not saved |
| `empty` | First search; no Movie was confirmed, and the empty result was saved |
| `city-not-found` | 404: no City has this GeoNames ID |
| `rate-limited` | 429: the client used up its searches of new Cities |
| `unavailable` | 503: the geocoder or the LLM failed |
| `error` | An unexpected error ended the search, such as the database being unavailable |
| `cancelled` | The client left before the search ended, for example by closing the page |

A search that waits for a simultaneous search of the same City records its own event, with the outcome it returned and without LLM fields.

## Tests

```powershell
dotnet test tests/UnitTests
dotnet test tests/IntegrationTests
```

Integration tests start a temporary Postgres container, so Docker must be running.
