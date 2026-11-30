# Spec Delta

## MODIFIED Requirements

### Requirement: Keep links and ratings from the first search
The system SHALL save a Movie's site IDs and ratings when the Movie is first stored. Searches SHALL NOT refresh them. Ratings SHALL NOT be refreshed at all, and stored site IDs SHALL NOT be changed; only missing site IDs can be filled in, by the backfill command.

#### Scenario: Shared Movie
- **WHEN** a Movie stored for one City is found for another
- **THEN** its links and ratings are the saved ones, and its site IDs are not looked up again

### Requirement: Keep searches working when site IDs cannot be found
The system SHALL return and save a City's result when looking up site IDs fails, using search links for the missing IDs and without marking the result partial. Missing IDs SHALL stay missing until the backfill command fills them in.

#### Scenario: ID source unavailable
- **WHEN** the site ID lookup fails after its retry during a first search
- **THEN** the response is 200 with `partial` unaffected, the Movies have search links for Rotten Tomatoes, Metacritic and MUBI, and the result is saved

#### Scenario: Temporary failure
- **WHEN** the site ID lookup fails temporarily and succeeds on a retry
- **THEN** the Movies have direct links for the IDs found

#### Scenario: Movie unknown to the ID source
- **WHEN** the ID source has no entry for a Movie's IMDb ID
- **THEN** that Movie has search links for Rotten Tomatoes, Metacritic and MUBI, and the other Movies are unaffected

#### Scenario: Request to the ID source
- **WHEN** site IDs are looked up for a first search
- **THEN** one request covers all new Movies in the result, identifies the app with a descriptive User-Agent, and sends no API key

## ADDED Requirements

### Requirement: Fill in missing site IDs on request
The system SHALL provide a command, run by hand without starting the web server, that looks up site IDs for every stored Movie missing at least one, and saves only the IDs that were missing. It SHALL report how many Movies it checked and updated, and SHALL report a failure of the ID source as a failure.

#### Scenario: ID found after a failed search
- **WHEN** a Movie was saved with no site IDs because the ID source failed, and the ID source now has its IDs
- **THEN** the command saves them, and later searches of any City with that Movie return direct links for them

#### Scenario: ID added to the ID source later
- **WHEN** a Movie has a stored Rotten Tomatoes ID but no MUBI ID, and the ID source now has a MUBI ID for it
- **THEN** the command saves the MUBI ID and leaves the Rotten Tomatoes ID unchanged

#### Scenario: Stored ID differs from the ID source
- **WHEN** a Movie has a stored Rotten Tomatoes ID and the ID source now returns a different one
- **THEN** the stored ID is unchanged

#### Scenario: Movie with every ID
- **WHEN** a Movie has all four site IDs
- **THEN** it is not looked up

#### Scenario: Still unknown
- **WHEN** the ID source still has no IDs for a Movie
- **THEN** the Movie is unchanged and counted as checked but not updated

#### Scenario: Ratings
- **WHEN** the command updates a Movie
- **THEN** its ratings and other metadata are unchanged

#### Scenario: Many Movies
- **WHEN** more than 50 Movies are missing site IDs
- **THEN** they are looked up 50 at a time, one request after another

#### Scenario: ID source unavailable
- **WHEN** the ID source fails after its retry
- **THEN** the command stops, reports the failure and the Movies updated before it, exits with a non-zero code, and running it again later is safe

#### Scenario: Nothing to fill in
- **WHEN** no stored Movie is missing a site ID
- **THEN** the command sends no request and reports that nothing needed checking
