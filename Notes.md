# Things learned during this project:

- Storing secrets in ASP.NET Core
- Building the API first
- Letting go of TDD and instead treating it as a step towards TDD by writing tests after
- Some topics to write about: https://open.substack.com/pub/devleaderweekly/p/side-projects-and-soft-skills-in

# Tradeoffs

- `Microsoft.Extensions.AI` (`IChatClient`) for the LLM, instead of a provider SDK or MS Agent Framework
  - Started with the Google Gen AI .NET SDK (Gemini), chosen over MS Agent Framework for simplicity
  - Switched so the provider is a config setting behind one interface (OpenAI by default) instead of code tied to one SDK
  - Still simpler than Agent Framework, which is built for agents and workflows; this app makes one prompt-and-response call

## Vertical Slice Architecture
  - [YT: Vertical Slice Architecture: How Does it Compare to Clean Architecture](https://www.youtube.com/watch?v=T-EwN9UqRwE)
  - https://codeopinion.com/restructuring-to-a-vertical-slice-architecture/
  - https://www.architecture-weekly.com/p/my-thoughts-on-vertical-slices-cqrs
  - https://github.com/nadirbad/VerticalSliceArchitecture (Has tests)

### VSA: [YT: How to structure your .NET / C# API's by Jono Williams](https://www.youtube.com/watch?v=ZA2X1gaAhJk)

  - **Endpoint:** self-contained unit of work comprised of three things:
    1. Mapping to a path. Also providing a summary, and adding a validator.
    2. Describing the Request and Response contracts.
    3. The actual Handle logic of taking the request and generating the response. The handler can optionally be outside the endpoint (but in the same folder) according to Oskar Dudycz's article.

## Ratings as Movie columns, not a separate table

Ratings (IMDb, Rotten Tomatoes, Metacritic) and site IDs are nullable columns on Movie.

- There are three fixed sources, each with at most one value per Movie. Fixed attributes of an entity belong on it as columns; that is normal normalization.
- A ratings table would mean 0 to 3 rows per Movie, a join or `Include()` on every search, and code to turn rows back into named ratings.
- Each column keeps its own type: IMDb is a `decimal` out of 10, the others are `int` out of 100. A shared table needs one value type for all.
- Ratings are written once and never refreshed, so there is no history to keep.

A separate table would be better if sources were added often, ratings were refreshed with history, or each rating carried several fields (vote count, fetched date). Moving three columns into a table later is a small migration.

# Telemetry glossary

Learned while building `add-observability`. A City search is the example throughout.

- **Telemetry:** data the running app sends about itself, so you can find out later what happened (e.g. why a search returned 503 at 3 a.m.).
- **Observability:** being able to answer "what happened, and why?" from telemetry, without adding code and redeploying.
- **Signals:** the three kinds of telemetry.
  - **Logs:** single messages with a time and a **severity** (Trace < Debug < Information < Warning < Error < Critical), e.g. `Warning: No match found for suggested movie Amelie (2001)`.
  - **Traces:** the path of one request through everything it touched, with timings.
  - **Metrics:** numbers combined over time, e.g. 503 responses per 15 minutes.
- **Structured logging:** `{Title}` in `"No match found for {Title}"` is stored as its own field, not just pasted into the text, so you can query "all Warnings where Year < 1960".
- **Span:** one timed piece of work in a trace, e.g. one OMDb call (310 ms, status 200). In .NET a span is a `System.Diagnostics.Activity`.
- **Trace:** the tree of spans for one request, sharing a **trace ID**. Logs written during the request carry the same ID, so a log line leads to its trace:

  ```
  POST /cities/2648579/search            5.3 s   <- root (server) span
   ├─ chat gpt-6-luna                    4.1 s   <- LLM call, with token counts
   ├─ GET omdbapi.com  "Trainspotting"   0.3 s
   ├─ POST query.wikidata.org            0.8 s
   └─ INSERT INTO movies ...             0.02 s
  ```

- **Attributes (tags):** key-value details on a span, e.g. `url.path`, `http.response.status_code`. Some can leak private data (`client.address` is the user's IP; an OMDb URL contains the API key), so those must be removed or redacted.
- **Sampling:** keeping only some traces to save money, e.g. at most 5 traces per second.
- **Instrumentation:** the code that produces telemetry.
  - **Automatic:** libraries that already create spans for common work: incoming ASP.NET Core requests, outbound `HttpClient` calls, Npgsql database calls.
  - **Manual:** written yourself, e.g. the search event logged once per City search.
- **Exporter:** sends recorded telemetry to a destination. Recording and exporting are separate, so one codebase can send to different places by changing settings only.
  - **OTLP** (OpenTelemetry Protocol): the standard format; any compatible tool can receive it.
  - **Aspire dashboard:** free local web page (in Docker) that receives OTLP. Used in development.
  - **Azure Monitor / Application Insights:** Microsoft's paid cloud service. Used in production; found through a connection string.
  - **In-memory exporter:** used in tests; puts spans in a list for assertions.
- **OpenTelemetry (OTel):** the vendor-neutral standard and libraries for all of the above. Instrumentation is written once; switching vendor means switching exporters.
- **Distro (distribution):** a ready-made bundle of OpenTelemetry packages with defaults, like a Linux distribution. `Microsoft.OpenTelemetry` adds the common instrumentation and the Azure Monitor and OTLP exporters with one call, `UseMicrosoftOpenTelemetry(...)`.
- **`TracerProvider`:** the object that connects instrumentation to exporters: decides which spans to record, samples them, and hands them to exporters.

Lesson from task 1.2: `Microsoft.OpenTelemetry` builds no `TracerProvider` when no exporter is configured, so nothing is traced. Logs still work, because logging belongs to ASP.NET Core and not to the distro. Integration tests therefore give it an OTLP endpoint that nothing listens on (`http://localhost:1`), so the real pipeline runs and the in-memory exporter can collect spans.
