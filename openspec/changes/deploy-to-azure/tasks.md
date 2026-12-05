# Tasks

## 1. Client address behind the proxy

- [x] 1.1 Cover forwarded headers with integration tests that run the API with `FORWARDEDHEADERS_ENABLED=true` (what the `ASPNETCORE_FORWARDEDHEADERS_ENABLED` app setting turns on): two clients with different `X-Forwarded-For` from one proxy address are limited separately; a client that has reached the limit and sends `X-Forwarded-For: <other>, <its own>` still gets 429; a request with `X-Forwarded-Proto: https` isn't redirected; and no telemetry contains the forwarded address. Add a test that without the setting `X-Forwarded-For` is ignored. Change code only if a test fails. Verify the tests pass
- [x] 1.2 Document `ASPNETCORE_FORWARDEDHEADERS_ENABLED` under Settings in `README.md`: what it does, and why it is safe only behind App Service's front end. Verify the README names the same setting the tests use

## 2. Migrations as a deploy step

- [x] 2.1 Add `deploy/create-app-role.sql`, run by `psql` as the admin user with the password as a `psql` variable, which creates the `flixity_app` role that can read and write rows in `public` but not change the schema, with default privileges for tables and sequences that later migrations create. Verify an integration test that runs the script on a new database, then applies the migrations as the admin, and as `flixity_app` saves and reads a City, while `CREATE TABLE` is refused
- [x] 2.2 Write the migration steps in `docs/deployment.md`: generate the idempotent script with `dotnet ef migrations script --idempotent`, review it, and apply it with `psql` from the `postgres:17-alpine` image. Verify by following the steps against a new database in the local `compose.yaml` container, twice, and checking that the second run changes nothing and the featured Cities are there

## 3. Azure resources

Each step is run by the owner, signed in with `az login`, and added to `docs/deployment.md` as it is done. Recheck prices on the day.

- [ ] 3.1 Create the resource group and the Flexible Server (B1ms, 32 GB, Postgres 17, UK South, public access with no firewall rules) and the `flixity` database. Verify with `az postgres flexible-server show` that the SKU and storage are the free-account ones, and that the portal shows no charge
- [ ] 3.2 Allow the owner's IP, run `create-app-role.sql` and the migration script from task 2.2, then remove the owner's IP rule. Verify that `psql` as `flixity_app` lists the featured Cities, and that `az postgres flexible-server firewall-rule list` is empty afterwards
- [ ] 3.3 Create the Key Vault (RBAC) with the secrets `db-connection` (as `flixity_app`, `SSL Mode=VerifyFull`), `openai-api-key` and `omdb-api-key`; the F1 Linux plan and the .NET 10 web app with a system-assigned identity, HTTPS Only, and *Key Vault Secrets User* on the vault; and the app settings `ConnectionStrings__Database`, `OPENAI_API_KEY` and `OMDB_API_KEY` as Key Vault references, plus `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`. Add a firewall rule for each of the app's `possibleOutboundIpAddresses`. Verify each Key Vault reference shows as resolved in the portal
- [ ] 3.4 Create the workspace-based Application Insights resource, set `APPLICATIONINSIGHTS_CONNECTION_STRING`, set the 0.15 GB daily cap with an over-quota alert, add the alert for 3 or more 503 responses in 15 minutes, and an Azure budget alert. Set the OpenAI spending limit. Verify each alert and the budget are listed in the portal, and the limit in the OpenAI dashboard
- [ ] 3.5 Publish, zip and deploy the app with `az webapp deploy --type zip`, as `docs/deployment.md` describes. Verify `GET https://<app>.azurewebsites.net/cities/featured` returns the featured Cities, and that a plain `http://` request is redirected once to HTTPS

## 4. Deployment check

- [ ] 4.1 With the owner, search one City not yet saved and then search it again. Verify the first is saved and the second cached, and that Application Insights shows the request trace with LLM, OMDb, Wikidata and database spans and both search events, with no API key or IP address
- [ ] 4.2 Check the rate limit's client address: search an unknown GeoNames ID 21 times from the owner's network and get 429 on the 21st; send one more with a made-up `X-Forwarded-For` and still get 429; search once from a different network (such as a phone hotspot) and don't get 429. Verify the results match, and that only free Open-Meteo calls were made

## Workflow follow-up

- A week after going live, check the F1 Quotas page (CPU and bandwidth) and whether Open-Meteo has refused requests; move to Basic B1 or replace the geocoder if either is a problem.
- Set a reminder before the Flexible Server free year ends to choose between paying for it and moving to Neon.
- Before archiving, offer a /code-review of the branch, then archive and update `CLAUDE.md` and the README roadmap as `openspec/config.yaml` describes.
