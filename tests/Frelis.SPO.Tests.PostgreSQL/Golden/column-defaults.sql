CREATE TABLE "DeclaredDefaultItem" ("Id" integer NOT NULL, "Amount" integer NOT NULL DEFAULT (43), PRIMARY KEY ("Id"));
-- FrankenSPO migration script: stream 'app', version 1, 'DeclareInitialDefault', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE TABLE "DeclaredDefaultItem" ("Id" integer NOT NULL, "Amount" integer NOT NULL DEFAULT (43), PRIMARY KEY ("Id"));
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
-- FrankenSPO migration script: stream 'app', version 2, 'ChangeDeclaredDefault', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
ALTER TABLE "DeclaredDefaultItem" ALTER COLUMN "Amount" SET DEFAULT (43);
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
