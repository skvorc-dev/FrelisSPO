-- FrankenSPO migration script: stream 'app', version 1, 'M1', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE SCHEMA IF NOT EXISTS "sales";
CREATE TABLE "sales"."Item" ("Id" uuid NOT NULL, "CreatedAt" timestamp with time zone NOT NULL, "ModifiedAt" timestamp with time zone NOT NULL, "IsDeleted" boolean NOT NULL, "DeletedAt" timestamp with time zone, "Version" bigint NOT NULL, "CreatedBy" character varying(250) COLLATE "C", "ModifiedBy" character varying(250) COLLATE "C", "DeletedBy" character varying(250) COLLATE "C", "Name" character varying(40) COLLATE "C" NOT NULL, "Buyer" uuid, PRIMARY KEY ("Id"));
CREATE SCHEMA IF NOT EXISTS "crm";
CREATE TABLE "crm"."Item" ("Id" uuid NOT NULL, "CreatedAt" timestamp with time zone NOT NULL, "ModifiedAt" timestamp with time zone NOT NULL, "IsDeleted" boolean NOT NULL, "DeletedAt" timestamp with time zone, "Version" bigint NOT NULL, "CreatedBy" character varying(250) COLLATE "C", "ModifiedBy" character varying(250) COLLATE "C", "DeletedBy" character varying(250) COLLATE "C", "Name" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("Id"));
CREATE SCHEMA IF NOT EXISTS "app";
CREATE TABLE "app"."SnTag" ("Id" uuid NOT NULL, "CreatedAt" timestamp with time zone NOT NULL, "ModifiedAt" timestamp with time zone NOT NULL, "IsDeleted" boolean NOT NULL, "DeletedAt" timestamp with time zone, "Version" bigint NOT NULL, "CreatedBy" character varying(250) COLLATE "C", "ModifiedBy" character varying(250) COLLATE "C", "DeletedBy" character varying(250) COLLATE "C", "Name" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("Id"));
CREATE SCHEMA IF NOT EXISTS "app";
CREATE TABLE "app"."SnTags" ("SnBuyer" uuid NOT NULL, "SnTag" uuid NOT NULL, PRIMARY KEY ("SnBuyer", "SnTag"));
CREATE INDEX "ix_Item_Buyer" ON "sales"."Item" ("Buyer");
CREATE INDEX "ix_SnTags_SnTag" ON "app"."SnTags" ("SnTag");
ALTER TABLE "sales"."Item" ADD CONSTRAINT "fk_Item_Buyer" FOREIGN KEY ("Buyer") REFERENCES "crm"."Item" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app"."SnTags" ADD CONSTRAINT "fk_SnTags_SnBuyer" FOREIGN KEY ("SnBuyer") REFERENCES "crm"."Item" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE "app"."SnTags" ADD CONSTRAINT "fk_SnTags_SnTag" FOREIGN KEY ("SnTag") REFERENCES "app"."SnTag" ("Id") DEFERRABLE INITIALLY IMMEDIATE;
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
