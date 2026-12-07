-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
ALTER TABLE "app_HmNote" ADD COLUMN "spo_type" uuid NOT NULL DEFAULT '4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f701';
ALTER TABLE "app_HmNote" ADD COLUMN "Level" integer;
CREATE INDEX "ix_app_HmNote_spo_type" ON "app_HmNote" ("spo_type");
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
