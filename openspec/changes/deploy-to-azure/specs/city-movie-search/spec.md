# Spec Delta

## Purpose

Keeps the limit on uncached searches per client when the API runs behind a hosting proxy.

## MODIFIED Requirements

### Requirement: Limit uncached searches per IP
The system SHALL allow 20 searches that are not served from saved results per IP address in each 60-minute window, and reject further ones with 429 ProblemDetails and a `Retry-After` of the time left. IPv6 addresses in one /64 network count as one address. The IP address is the client's: when the system is deployed behind a trusted hosting proxy, it is the address that proxy reports for the client, and a client SHALL NOT be able to change it by sending forwarding headers of its own.

#### Scenario: Limit exceeded
- **WHEN** an IP address that has used its 20 uncached searches searches another City that is not saved
- **THEN** the response is 429 with `Retry-After`, and no external service is contacted

#### Scenario: Cached search at the limit
- **WHEN** an IP address that has used its 20 uncached searches searches a City with a saved result
- **THEN** the saved result is returned

#### Scenario: Cached searches are not counted
- **WHEN** an IP address makes more than 20 searches of a City with a saved result
- **THEN** all succeed and none count towards the limit

#### Scenario: Unsuccessful search
- **WHEN** an uncached search is partial, fails, or is for an unknown City
- **THEN** it counts towards the limit

#### Scenario: Waiting for another search
- **WHEN** a search waits for a simultaneous search of the same City and receives its result or outcome
- **THEN** the waiting search does not count towards the limit

#### Scenario: Other endpoints
- **WHEN** an IP address has reached the limit
- **THEN** city suggestions and featured Cities still work for it

#### Scenario: Time left
- **WHEN** a client is rejected 59 minutes into its window
- **THEN** `Retry-After` is at most 60 seconds

#### Scenario: Same IPv6 network
- **WHEN** a client uses several addresses in one /64 network
- **THEN** their uncached searches share one limit

#### Scenario: Different IP address
- **WHEN** one IP address has reached the limit
- **THEN** an uncached search from another IP address is allowed

#### Scenario: Clients behind the hosting proxy
- **WHEN** the system runs behind its hosting proxy, and one client has used its 20 uncached searches
- **THEN** an uncached search by a different client, reaching the system through the same proxy, is not rejected

#### Scenario: Forged forwarding header behind the proxy
- **WHEN** a client that has used its 20 uncached searches sends another one with its own `X-Forwarded-For` header naming a different address, through the hosting proxy
- **THEN** the response is 429

#### Scenario: Forwarding header without a trusted proxy
- **WHEN** the system is not configured to trust a hosting proxy and a client sends `X-Forwarded-For`
- **THEN** the header is ignored and the limit uses the address the connection came from
