# Tasks

## 1. Report Wikidata failures

- [x] 1.1 Make `IMovieSiteIdClient.FindSiteIdsAsync` return null when Wikidata fails and an empty dictionary when it answers with nothing, and have the search handler treat null as no IDs; verify the Wikidata client's unit tests for each failure now expect null, a test that a successful answer with no rows is empty and not null, and that the integration tests for an unavailable ID source still pass

## 2. Backfill command

- [x] 2.1 Add a `SiteIdBackfill` slice that looks up every Movie missing a site ID in batches of 50 ordered by `Id`, fills only null IDs, saves each batch, and stops at the first failed batch with a report of checked, updated and failed; verify integration tests with the fake client for every scenario in the spec's "Fill in missing site IDs on request", and that a saved result shows the new direct links afterwards
- [ ] 2.2 Run the command from `src/Program.cs` when started with `backfill-site-ids`, printing the report and exiting with 0, or 1 on failure, without starting the web server; document it in `README.md` and add the slice to `CLAUDE.md`'s Structure and the change to its build order; verify by running the documented command against the development database and checking that no web server starts

## 3. Real-service check

- [ ] 3.1 Run all tests, then run the command against the development database with the real Wikidata; verify the report's counts, that existing IDs are unchanged, and that a second run updates nothing

## Workflow follow-up

- Archive the change after the owner reviews the run, and list it as done in `CLAUDE.md`'s Planning section.
