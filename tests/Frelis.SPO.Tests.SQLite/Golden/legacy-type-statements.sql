INSERT INTO "LtAsset" ("Id", "Kind", "Code", "Wheels") VALUES ($p0, $p1, $p2, $p3)
SELECT "h"."Id", "h"."Kind", "h"."Code", "h"."Wheels", "h_1"."Floors" FROM "LtAsset" AS "h" LEFT JOIN "LtBuilding" AS "h_1" ON "h_1"."Id" = "h"."Id"
SELECT "Id", "Kind", "Code", "Wheels" FROM "LtAsset" WHERE ("Kind" IS NOT NULL AND ("Kind" IN (SELECT value FROM json_each($p0))))
SELECT "h"."Id", "h"."Kind", "h"."Code", "h"."Wheels", "h_1"."Floors" FROM "LtAsset" AS "h" LEFT JOIN "LtBuilding" AS "h_1" ON "h_1"."Id" = "h"."Id" WHERE ("h"."Kind" IS NOT NULL AND ("h"."Kind" IN (SELECT value FROM json_each($p0))))
SELECT "h"."Id", "h"."Kind", "h"."Code", "h"."Wheels", "h_1"."Floors" FROM "LtAsset" AS "h" LEFT JOIN "LtBuilding" AS "h_1" ON "h_1"."Id" = "h"."Id" WHERE (NOT ("h"."Kind" IS NOT NULL AND ("h"."Kind" IN (SELECT value FROM json_each($p0)))))
