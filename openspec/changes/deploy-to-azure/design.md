# Design

## Context

Based on October 2026 research: `research/postgres-hosting.md` on branch `origin/research/postgres-hosting`. Recheck prices before deploying. The migration step follows `add-city-lookup`.

- Flexible Server B1ms is free for 12 months (750 h/month, 32 GB storage, 32 GB backup), then about $16/month at East US prices.
- VNet access needs a Basic or higher App Service plan, a subnet and private DNS.
- Neon free suspends after 5 minutes idle, with 100 CU-h/month and 1 GB per project.
- Supabase free fits less well: it pauses after 7 days idle, and direct connections are IPv6-only.
- All are standard Postgres. Lock-in comes only from Entra authentication, Supabase APIs or Azure-only extensions.

App Service Free (F1), from Microsoft Learn (checked 2026-12-05):

- Shared compute: the app runs on VMs shared with other customers' apps, with no SLA and no Always On.
- Quotas: CPU per 5 minutes and per day (60 minutes), 1 GB memory, and 165 MB of outgoing bandwidth a day. An app over its CPU or bandwidth quota is stopped, and answers every request with 403 until the quota resets at midnight UTC.
- TLS on the default `*.azurewebsites.net` host name is included; custom domains with managed certificates need Basic.
- On Linux, TLS ends at App Service's front end, which forwards requests over HTTP with `X-Forwarded-For` and `X-Forwarded-Proto`. ASP.NET Core ignores these headers unless forwarded headers are turned on. Without them, the app sees the proxy's address and `http`, so `UseHttpsRedirection` can loop.

## Goals / Non-Goals

**Goals:** low cost, portable Postgres, secrets outside source control.

**Non-Goals:** CI/CD, VNet, multiple instances, automatic scale-out, custom domain, infrastructure as code (resources are created with documented `az` commands).

## Decisions

- **API:** one App Service instance on a Free F1 Linux plan in UK South, .NET 10 runtime, HTTPS Only. The per-City lock relies on one instance, and F1 can't scale out. Chosen over Basic B1 (about $13/month) to keep the cost at zero; the quotas and cold starts are acceptable for a portfolio app with little traffic, and moving to B1 later is a plan change with no code change.
- **Region:** UK South for everything, close to the featured Cities and the owner. App Service and Postgres in the same region keep database calls fast.
- **Client address:** turn on ASP.NET Core's built-in forwarded headers with the `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` app setting, instead of writing middleware. It forwards `X-Forwarded-For` and `X-Forwarded-Proto` from any peer, but takes only the last address (`ForwardLimit` 1), which App Service's front end appends itself, so a client can't choose it. That's only safe because nothing but the front end can reach the app, so the setting is on in App Service only, never by default. App Service has no fixed proxy address range to list in `KnownProxies`, which is why the built-in flag fits.
- **Database:** Flexible Server Burstable B1ms, 32 GB, Postgres 17 to match `compose.yaml`. Keep the connection pool small because B1ms allows 35 user connections (`Maximum Pool Size=10` is already the app's default).
- **Network:** public endpoint allowlisting every address in the app's `possibleOutboundIpAddresses` (not only the current ones, which change within that list), over TLS with `SSL Mode=VerifyFull`. Reject the "any Azure service" rule because it admits other tenants. The owner's IP is allowed only while migrating, then removed.
- **Secrets:** Key Vault (Standard, RBAC permissions) holds the database connection string and the OpenAI and OMDb keys. App settings reference them with `@Microsoft.KeyVault(VaultName=...;SecretName=...)`, resolved by the app's system-assigned managed identity, which gets *Key Vault Secrets User*. No code changes: the app still reads `ConnectionStrings:Database`, `OPENAI_API_KEY` and `OMDB_API_KEY` from configuration, and user secrets still work locally. Setting names use `__` for `:` because Linux environment variables can't contain colons. The Application Insights connection string is a plain app setting: it identifies where to send telemetry, not a credential to read anything. Entra authentication for Postgres stays out, for portability.
- **Migrations:** generate an idempotent SQL script with `dotnet ef migrations script --idempotent`, review it, and apply it with `psql` (from the `postgres:17-alpine` image, so nothing extra to install) as the server's admin user before deploying the app. Chosen over a migrations bundle because a script can be read before it runs. The app connects as a separate `flixity_app` role that can read and write rows but not change the schema; default privileges give it the same access to tables created by later migrations. The app never migrates at startup.
- **Deploying the app:** `dotnet publish` to a folder, zip it, and `az webapp deploy --type zip`. Documented in `docs/deployment.md` with the resource setup, so a deploy is repeatable without CI/CD.
- **Spending:** set an OpenAI spending limit before going live, and an Azure budget alert.
- **Telemetry (from `add-observability`):** create a workspace-based Application Insights resource and give the app its connection string. Set a daily cap of about 0.15 GB with an over-quota alert, and alert on 3 or more 503 responses in 15 minutes.
- **After the free period:** Neon free is the fallback; move with `pg_dump` and `pg_restore`.

## Risks / Trade-offs

- [Outbound IPs can change] → allowlist all possible outbound IPs; recheck them after any plan change.
- [Open-Meteo quota may be shared by outbound IP, and F1 shares its outbound IPs with other customers] → check after deployment; replace the geocoder if needed.
- [F1 quotas stop the app with 403 until midnight UTC] → check the plan's Quotas page after the first week. Telemetry export counts as outgoing bandwidth, so the ingestion cap also keeps it well under 165 MB. Move to B1 if the app hits a quota.
- [Cold starts without Always On] → the first request after idle waits for start-up and the first database connection; accepted for now.
- [Forwarded headers trust any peer] → safe only behind App Service's front end; the setting is never on by default, and the deployment check confirms that a client-supplied `X-Forwarded-For` doesn't change the limit.
- [A Key Vault reference that fails to resolve gives the app the literal `@Microsoft.KeyVault(...)` text] → check each reference's status in the portal after setup; the first search after deployment fails loudly if a key is wrong.
- [Costs after the free period] → set an Azure budget alert.

## Migration Plan

Create resources, configure secrets and firewall, create the app role, apply migrations, deploy, then verify featured Cities, a first search and a cached search, the rate limit's client address, and telemetry in Application Insights. Roll back by redeploying the previous zip; use a forward fix or point-in-time restore for the database.

## Open Questions

None. Resolved 2026-12-05: Free F1 Linux in UK South, and Key Vault references at launch.
