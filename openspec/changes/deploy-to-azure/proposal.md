# Proposal

## Why

The API needs a low-cost production home with managed secrets and a safe way to apply schema changes.

## What Changes

- Host the API on one Azure App Service instance (Free F1, Linux, UK South).
- Host Postgres on Azure Database for PostgreSQL Flexible Server.
- Keep secrets in Key Vault, read by App Service through Key Vault references.
- Apply database migrations as a separate deploy step.
- Rate-limit uncached searches by the client's address that App Service forwards, not by the proxy's.
- CI/CD pipelines remain out of scope.

## Capabilities

### New Capabilities

None: this changes hosting, not API behaviour.

### Modified Capabilities

- `city-movie-search`: behind App Service's front end every request comes from the proxy, so the per-IP limit on uncached searches must use the client's address that the proxy forwards, and a client must not be able to choose its own.

## Impact

- Depends on `add-observability` and `add-movie-links-and-ratings`.
- Azure resources with costs after the free period.
- App configuration and deployment documentation.
