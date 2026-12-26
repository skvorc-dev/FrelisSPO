DELETE FROM "HsCreditNote" WHERE ("Id" IN (SELECT "h"."Id" FROM "HsDocument" AS "h" WHERE ("h"."IsDeleted" IS NOT NULL AND "h"."IsDeleted" = @p0)));
DELETE FROM "HsDocument" WHERE ("IsDeleted" IS NOT NULL AND "IsDeleted" = @p0)
