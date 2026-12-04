# search-telemetry Specification

## Purpose

Makes failed searches and poor Movie suggestions visible to the owner, without recording personal data, secrets or LLM content.

## Requirements

### Requirement: Record every City search
The system SHALL record one search event for every request to search a City's Movies, with the City's GeoNames ID, the outcome and the duration. The outcome is one of `saved`, `cached`, `partial`, `empty`, `city-not-found`, `rate-limited`, `unavailable`, `error` or `cancelled`. When the search asked the LLM for Movies, the event SHALL also have the LLM provider and the model, and, if the LLM answered, the number of Movies suggested and the number saved.

#### Scenario: First search saved
- **WHEN** a first search of a City suggests 12 Movies and saves 8
- **THEN** one event has the GeoNames ID, outcome `saved`, the provider and model, 12 suggested, 8 saved and the duration

#### Scenario: Saved result returned
- **WHEN** a City with a saved result is searched
- **THEN** one event has outcome `cached` and no provider, model or counts

#### Scenario: Partial result
- **WHEN** a search returns a partial result
- **THEN** its event has outcome `partial`, the number suggested, and 0 saved

#### Scenario: No Movies survive
- **WHEN** a first search finishes without failures and saves a result with no Movies
- **THEN** its event has outcome `empty` and 0 saved

#### Scenario: Search refused or failed
- **WHEN** a search returns 404, 429 or 503
- **THEN** its event has outcome `city-not-found`, `rate-limited` or `unavailable`

#### Scenario: LLM did not answer
- **WHEN** a search fails because the LLM is unavailable
- **THEN** its event has outcome `unavailable`, the provider and model, and no counts

#### Scenario: Unexpected failure
- **WHEN** a search fails because of an unexpected error, such as the database being unavailable, including after its result was saved
- **THEN** its event has outcome `error`

#### Scenario: Client leaves
- **WHEN** the client cancels the request before the search ends, for example by closing the page
- **THEN** its event has outcome `cancelled`, not `error`

#### Scenario: Waiting for a simultaneous search
- **WHEN** a search waits for a simultaneous search of the same City and receives its outcome
- **THEN** each search records its own event, and only the one that asked the LLM has a provider, model and counts

### Requirement: Record failures at defined severities
The system SHALL record failures and notable outcomes at these severities:

| Event | Severity |
|---|---|
| No matching City, empty result, search rate limit hit | Information |
| Suggested Movie not found by the metadata source, with its title and year | Warning |
| Metadata source error or quota refusal, site ID lookup failure | Warning |
| LLM attempt that fails and is retried | Warning |
| LLM failure ending a search, unusable data from the LLM, geocoder failure, unexpected error | Error |

#### Scenario: Suggested Movie not found
- **WHEN** "Amelie" from 2001 is suggested and the metadata source has no match
- **THEN** a Warning is recorded with the title "Amelie" and the year 2001 as separate fields

#### Scenario: Quota refusal
- **WHEN** the metadata source refuses a request because of its quota
- **THEN** a Warning is recorded, and the search event has outcome `partial`

#### Scenario: Site ID lookup failure
- **WHEN** the site ID lookup fails after its retry
- **THEN** a Warning is recorded, and the search event has outcome `saved`

#### Scenario: Unusable LLM data
- **WHEN** the LLM returns data that cannot be used, and the second attempt succeeds
- **THEN** an Error is recorded for the first attempt, and the search completes normally

#### Scenario: LLM unavailable
- **WHEN** both LLM attempts time out
- **THEN** a Warning is recorded for the first attempt and an Error for the failed search

#### Scenario: Unusable LLM data twice
- **WHEN** the LLM returns data that cannot be used on both attempts
- **THEN** an Error is recorded for the first attempt and one Error for the failed search, not one for the second attempt as well

#### Scenario: Geocoder unavailable
- **WHEN** the geocoder is unavailable during a City lookup or a first search
- **THEN** an Error is recorded

#### Scenario: Expected outcomes
- **WHEN** a search returns 404 or 429, or saves a result with no Movies
- **THEN** it is recorded at Information, not Warning or Error

### Requirement: Trace requests and their dependencies
The system SHALL trace each incoming request, and SHALL record its calls to the geocoder, the LLM, the metadata source, the site ID source and the database in the same trace. Each LLM call SHALL record the provider, the model and the input and output token counts.

#### Scenario: First search
- **WHEN** a first search of a City completes
- **THEN** one trace contains the incoming request, the LLM call, the metadata source calls, the site ID lookup and the database calls

#### Scenario: LLM call
- **WHEN** the LLM is asked for Movies
- **THEN** its trace entry has the provider, the model, and the input and output token counts

### Requirement: Keep LLM content out of telemetry
The system SHALL NOT record the prompt sent to the LLM or the response it returns, including suggested Blurbs.

#### Scenario: First search
- **WHEN** a first search asks the LLM for Movies
- **THEN** no log, trace or metric contains the prompt text or the response text

### Requirement: Keep secrets and IP addresses out of telemetry
The system SHALL NOT record API keys or client IP addresses in logs, traces or metrics, including the IP addresses used for rate limiting.

#### Scenario: Metadata source request
- **WHEN** the metadata source is called with its API key in the URL
- **THEN** the recorded URL does not contain the key, in either the trace or the logs

#### Scenario: LLM request
- **WHEN** the LLM is called
- **THEN** no telemetry contains the LLM API key

#### Scenario: Client IP address
- **WHEN** a client searches a City, including one that is rate limited
- **THEN** no telemetry contains the client's IP address

### Requirement: Send telemetry only where configured
The system SHALL send telemetry to an OTLP endpoint when one is configured, to Azure Monitor when its connection string is configured, and to both when both are. With neither configured, the system SHALL run normally and send telemetry nowhere.

#### Scenario: Nothing configured
- **WHEN** the app starts without an OTLP endpoint or an Azure Monitor connection string
- **THEN** it starts, and searches work as before

#### Scenario: Local dashboard
- **WHEN** an OTLP endpoint is configured in development and a City is searched
- **THEN** the dashboard at that endpoint shows the request's trace, its logs and the search event

### Requirement: Keep telemetry from affecting responses
The system SHALL return the same responses whether or not telemetry can be sent.

#### Scenario: Telemetry destination unavailable
- **WHEN** the configured OTLP endpoint cannot be reached
- **THEN** searches return the same responses as without telemetry, with no added delay that a client would notice
