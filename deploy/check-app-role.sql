-- Checks that the flixity_app role works after create-app-role.sql and the migrations:
-- it can read the seeded featured Cities. Run it with psql as flixity_app; docs/deployment.md
-- has the command. It's a file rather than psql -c because Windows PowerShell 5.1 strips the
-- double quotes that EF Core's PascalCase table and column names need.

SELECT "Name", "Country"
FROM "Cities"
WHERE "IsFeatured"
ORDER BY "Name";
