SELECT "h"."Id" AS "Id", "h"."Code" AS "Code" FROM "LtAsset" AS "h" WHERE (NOT ("h"."Kind" IS NOT NULL AND ("h"."Kind" IN (SELECT "Id" FROM "AppTypes" WHERE "Id" IS NOT NULL AND "Name" IN ('Machine.Vehicle')))));
SELECT "Id" AS "Id", "Code" AS "Code" FROM "LtAsset" WHERE ("Kind" IS NOT NULL AND ("Kind" IN (SELECT "Id" FROM "AppTypes" WHERE "Id" IS NOT NULL AND "Name" IN ('Machine.Vehicle'))))
