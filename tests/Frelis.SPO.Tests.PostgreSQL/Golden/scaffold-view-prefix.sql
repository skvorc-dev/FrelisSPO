-- FrankenSPO migration script: stream 'app', version 2, 'Change', for PostgreSQL.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
BEGIN;
SET LOCAL lock_timeout = '5000ms';
SET LOCAL standard_conforming_strings = on;
SET CONSTRAINTS ALL DEFERRED;
CREATE VIEW "app_v_VdPathView" AS SELECT "t"."Id" AS "Id", "t_r2"."Name" AS "Country", "t_r1"."Name" AS "Customer" FROM "app_VdInvoice" AS "t" LEFT JOIN "app_VdCustomer" AS "t_r1" ON "t"."Customer" = "t_r1"."Id" LEFT JOIN "app_VdCountry" AS "t_r2" ON "t_r1"."Country" = "t_r2"."Id" WHERE ("t"."IsDeleted" IS NOT DISTINCT FROM FALSE);
SET CONSTRAINTS ALL IMMEDIATE;
COMMIT;
