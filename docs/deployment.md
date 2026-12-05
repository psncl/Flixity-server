# Deploying to Azure

The API runs on Azure App Service (Free F1, Linux) and Postgres on Azure Database for PostgreSQL Flexible Server (Burstable B1ms), both in UK South. Secrets are in Key Vault. There is no CI/CD: each step here is run by hand, in PowerShell, from the repository root. The reasons for these choices are in `openspec/changes/deploy-to-azure/design.md`.

You need the Azure CLI (`az login`), Docker (for `psql`, so nothing else to install) and the .NET SDK.

## Database migrations

The API never changes the schema itself. It connects as `flixity_app`, which can read and write rows but not create or change tables. Migrations run before each deploy of the app, as the server's admin user, from a SQL script you read first.

### Once, on a new database: create the app's role

Run this **before** the first migration. Its default privileges give `flixity_app` access to every table the admin creates afterwards, which is why the order matters. It asks for `flixity_app`'s new password; keep it for the `db-connection` secret. Running it again only resets the password and the grants, which is also how to change the password.

```powershell
docker run --rm -it -v "${PWD}/deploy:/deploy:ro" postgres:17-alpine `
  psql "host=<server>.postgres.database.azure.com dbname=flixity user=<admin> sslmode=verify-full sslrootcert=system" `
  -f /deploy/create-app-role.sql
```

`sslmode=verify-full` checks that the server's certificate is valid and matches its name. `sslrootcert=system` checks it against the image's trusted root certificates, which include Azure's.

### Each deploy: apply new migrations

1. Generate the script. `--idempotent` makes it check each migration against `__EFMigrationsHistory` and skip the ones already applied, so the same script works on a new database and on one that's up to date:

   ```powershell
   dotnet ef migrations script --idempotent --project src/server.csproj --output artifacts/migrations.sql
   ```

2. Read `artifacts/migrations.sql`. Look out for `DROP` and `ALTER COLUMN` statements and data changes, and check they are what the new migrations intend.

3. Apply it as the admin user. `ON_ERROR_STOP` stops at the first error; each migration is in its own transaction, so the migrations before it stay applied:

   ```powershell
   docker run --rm -it -v "${PWD}/artifacts:/artifacts:ro" postgres:17-alpine `
     psql "host=<server>.postgres.database.azure.com dbname=flixity user=<admin> sslmode=verify-full sslrootcert=system" `
     -v ON_ERROR_STOP=1 -f /artifacts/migrations.sql
   ```

4. Then deploy the app. Run migrations first because the new code may need the new schema. Write migrations that the old code can still run with, so the app keeps working while the two steps happen.

The database firewall only admits App Service. To run these from your machine, allow your IP first and remove the rule afterwards (see [Firewall](#firewall)).

### Trying the steps locally

The same scripts work against the local `compose.yaml` container. From inside another container, the host is `host.docker.internal` and the port is 5433:

```powershell
docker compose exec db createdb -U flixity deploy_check
docker run --rm -it -v "${PWD}/deploy:/deploy:ro" postgres:17-alpine `
  psql "host=host.docker.internal port=5433 dbname=deploy_check user=flixity" -f /deploy/create-app-role.sql
docker run --rm -it -v "${PWD}/artifacts:/artifacts:ro" postgres:17-alpine `
  psql "host=host.docker.internal port=5433 dbname=deploy_check user=flixity" -v ON_ERROR_STOP=1 -f /artifacts/migrations.sql
```

Remove the database and the role afterwards, because roles belong to the whole server, not to one database:

```powershell
docker compose exec db dropdb -U flixity deploy_check
docker compose exec db psql -U flixity -d flixity -c "DROP ROLE flixity_app"
```

## Azure resources

Created in `deploy-to-azure` group 3; each step is added here as it is done.

### Firewall

Added in task 3.2.

## Deploying the app

Added in task 3.5.
