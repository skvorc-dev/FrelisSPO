INSERT INTO "DvItem" ("Id", "Name", "Number") VALUES ($p0, $p1, $p2)
SELECT "Stamp", "Doubled", "Touched" FROM "DvItem" WHERE ("Id" IN ($p0))
UPDATE "DvItem" SET "Number" = $p0 WHERE "Id" = $p1
SELECT "Doubled", "Touched" FROM "DvItem" WHERE ("Id" IN ($p0))
