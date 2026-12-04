# Tasks

## 1. Telemetry setup

- [x] 1.1 Add `Microsoft.OpenTelemetry` with incoming request, outbound HTTP and log export. Export over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, and to Azure Monitor only when `APPLICATIONINSIGHTS_CONNECTION_STRING` is set. Verify an integration test that the app starts and a saved search works with neither set
- [x] 1.2 Add a test helper that captures the API's logs (`FakeLogCollector`) and traces (in-memory exporter) in integration tests. Verify a test that a request to the featured Cities endpoint produces a request trace and that the helper sees it
- [x] 1.3 Document running the Aspire dashboard in Docker and the two settings in `README.md`. Verify, following the README, that a featured Cities request shows up in the dashboard, and that searches still answer normally with the endpoint set but the dashboard stopped
- [x] 1.4 Name the service `flixity-server` in telemetry with `OTEL_SERVICE_NAME` in `src/appsettings.json`, so the dashboard and Application Insights don't show `unknown_service:server`. Verify an integration test that the API's telemetry resource has that `service.name`

## 2. Privacy

- [x] 2.1 Remove the client IP address from request traces and make sure nothing else records it. Verify an integration test that a rate-limited search, given a known remote IP, has no telemetry containing that IP
- [x] 2.2 Make sure the OMDb API key is redacted from outbound HTTP traces and from HttpClient logs. Verify an integration test that runs the real OMDb client over a fake HTTP handler with a known key, and finds the key in no captured log or trace

## 3. Database and LLM tracing

- [x] 3.1 Add Npgsql's trace source and meter. Verify an integration test that a saved search's trace has database spans under the request
- [x] 3.2 Register the provider's `IChatClient` separately and wrap it in the `IChatClient` OpenTelemetry middleware, with sensitive data off. Verify an integration test with a fake inner chat client that the LLM span has the provider, the model and the token counts, and that no log or trace contains the prompt or the canned response text, then check that the OpenAI client still works with the documented setup

## 4. Search event

- [x] 4.1 Record the search event once per City search request, with GeoNames ID, outcome, duration, and provider, model, suggested and saved counts when the LLM was asked, as `ILogger` template fields. Verify integration tests for each outcome in the spec (`saved`, `cached`, `partial`, `empty`, `city-not-found`, `rate-limited`, `unavailable`, `error`, `cancelled`) and for two simultaneous searches of one City
- [x] 4.2 Update `CLAUDE.md` current state and document the search event's fields in `README.md`. Verify the README's example matches an event captured by a test

## 5. Severities

- [x] 5.1 Set the log levels in the spec's severity table: Information for 404, 429 and empty results; Warning for OMDb no match (title and year as fields), OMDb errors and quota, Wikidata failure, and retried LLM attempts; Error for unusable LLM data, the LLM failing a search, and geocoder failure. Verify unit tests with `FakeLogger` for each row, and an integration test that a quota refusal gives a Warning and a `partial` event

## 6. Integration check

- [x] 6.1 Run all tests. Then, with the Aspire dashboard running and the real services, search one City not yet saved and one saved City. Verify with the owner that the dashboard shows the trace with LLM, OMDb, Wikidata and database spans, the token counts, the search events, and no API key, IP address or prompt text

## Workflow follow-up

- The Application Insights resource, ingestion cap, over-quota alert and 503 alert (3 in 15 minutes) are built in `deploy-to-azure`.
- Before archiving, offer a /code-review of the branch, then archive and update `CLAUDE.md` as `openspec/config.yaml` describes.
