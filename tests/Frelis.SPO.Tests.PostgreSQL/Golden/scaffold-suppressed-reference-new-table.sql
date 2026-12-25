-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE TABLE "app_SrSource" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Name" character varying(20) COLLATE "C" NOT NULL, "Target" integer, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE INDEX "ix_app_SrSource_Target" ON "app_SrSource" ("Target");
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
