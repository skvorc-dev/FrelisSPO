-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE TABLE "app_ScShelf" ("Id" uuid NOT NULL, "Name" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "app_ScNote" ("Id" uuid NOT NULL, "Code" character varying(20) COLLATE "C" NOT NULL, "Memo" text COLLATE "C", "Body" text COLLATE "C" NOT NULL, "Rank" integer, "Shelf" uuid, PRIMARY KEY ("Id"));
CREATE TABLE "app_Order" ("Id" uuid NOT NULL, "Select" text COLLATE "C", PRIMARY KEY ("Id"));
CREATE INDEX "ix_app_ScNote_Shelf" ON "app_ScNote" ("Shelf");
CREATE INDEX "ix_app_ScNote_Code" ON "app_ScNote" ("Code");
ALTER TABLE "app_ScNote" ADD CONSTRAINT "fk_app_ScNote_Shelf" FOREIGN KEY ("Shelf") REFERENCES "app_ScShelf" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
