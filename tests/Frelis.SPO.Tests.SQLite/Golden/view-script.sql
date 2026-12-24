-- FrankenSPO migration script: stream 'app', version 2, 'Views', for SQLite.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- Needs SQLite 3.35.0 or later (SELECT sqlite_version()).
BEGIN;
PRAGMA defer_foreign_keys = ON;
CREATE VIEW "v_VcoOpenView" AS SELECT "Id" AS "Id", "Amount" AS "Amount", "Code" AS "Code" FROM "VcoOrder" WHERE ("Amount" >= 10);
CREATE VIEW "v_VcoOverOpenView" AS SELECT "Id" AS "Id", "Code" AS "Code" FROM "v_VcoOpenView";
CREATE VIEW "v_VcoTotalsView" AS SELECT "Code" AS "Id", COUNT(*) AS "Orders", COALESCE(SUM("Amount"), 0) AS "Total" FROM "VcoOrder" GROUP BY "Code";
-- Check: PRAGMA foreign_key_check returns no row before the commit.
COMMIT;
