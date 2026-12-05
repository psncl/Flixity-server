-- Creates the flixity_app role, which the API connects as. It can read and write rows,
-- but not create, change or drop tables: only the admin user, which applies migrations, can.
--
-- Run it with psql as the server's admin user, connected to the flixity database, BEFORE the
-- first migration, so that the default privileges below cover the tables migrations create.
-- docs/deployment.md has the full command. psql asks for flixity_app's new password, or takes
-- it as -v app_password=... (which leaves it in your shell history, so prefer the prompt).
--
-- Safe to run again: it then only sets the password and the grants, so it also rotates the password.

\set ON_ERROR_STOP on

\if :{?app_password}
\else
  \prompt 'New password for flixity_app: ' app_password
\endif

-- psql variables aren't substituted inside DO blocks, so each statement that needs one is built
-- with format() and run by \gexec. %L and %I quote the value safely.
SELECT 'CREATE ROLE flixity_app LOGIN'
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'flixity_app') \gexec

SELECT format('ALTER ROLE flixity_app LOGIN PASSWORD %L', :'app_password') \gexec

SELECT format('GRANT CONNECT ON DATABASE %I TO flixity_app', current_database()) \gexec

-- USAGE lets it see the schema's objects. Since Postgres 15, ordinary roles can't CREATE in
-- public, so it can't add tables. TRUNCATE, REFERENCES and TRIGGER aren't granted.
GRANT USAGE ON SCHEMA public TO flixity_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO flixity_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO flixity_app;

-- Tables and sequences that the current user (the admin, which runs migrations) creates later.
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO flixity_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO flixity_app;
