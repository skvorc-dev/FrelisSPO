DELETE FROM "HsCreditNote" WHERE ("Id" IN (SELECT "h"."Id" FROM "HsDocument" AS "h" WHERE ("h"."IsDeleted" IS $p0)));
DELETE FROM "HsDocument" WHERE ("IsDeleted" IS $p0)
