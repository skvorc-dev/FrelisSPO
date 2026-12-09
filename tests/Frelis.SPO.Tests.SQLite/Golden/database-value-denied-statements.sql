INSERT INTO "DvItem" ("Id", "Name", "Number") VALUES ($p0, $p1, $p2)
SELECT "Stamp", "Touched" FROM "DvItem" WHERE ("Id" IN ($p0))
UPDATE "DvItem" SET "Number" = $p0 WHERE "Id" = $p1
SELECT "Touched" FROM "DvItem" WHERE ("Id" IN ($p0))
