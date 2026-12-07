-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE TABLE "app_HdDocument" ("Id" uuid NOT NULL, "CreatedAt" timestamp with time zone NOT NULL, "ModifiedAt" timestamp with time zone NOT NULL, "IsDeleted" boolean NOT NULL, "DeletedAt" timestamp with time zone, "Version" bigint NOT NULL, "CreatedBy" character varying(250) COLLATE "C", "ModifiedBy" character varying(250) COLLATE "C", "DeletedBy" character varying(250) COLLATE "C", "spo_type" uuid NOT NULL, "Number" character varying(40) COLLATE "C" NOT NULL, "Total" integer, PRIMARY KEY ("Id"));
CREATE TABLE "app_HdCreditNote" ("Id" uuid NOT NULL, "Reason" character varying(40) COLLATE "C" NOT NULL, "Share" integer, PRIMARY KEY ("Id"));
CREATE TABLE "app_HdMemo" ("Id" uuid NOT NULL, "Text" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("Id"));
CREATE INDEX "ix_app_HdDocument_spo_type" ON "app_HdDocument" ("spo_type");
ALTER TABLE "app_HdCreditNote" ADD CONSTRAINT "fk_app_HdCreditNote_Id" FOREIGN KEY ("Id") REFERENCES "app_HdDocument" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
