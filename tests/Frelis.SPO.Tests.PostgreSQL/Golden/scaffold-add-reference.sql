-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
ALTER TABLE "app_ScNote" ADD COLUMN "Shelf" uuid CONSTRAINT "fk_app_ScNote_Shelf" REFERENCES "app_ScShelf" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
CREATE INDEX "ix_app_ScNote_Shelf" ON "app_ScNote" ("Shelf");
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
