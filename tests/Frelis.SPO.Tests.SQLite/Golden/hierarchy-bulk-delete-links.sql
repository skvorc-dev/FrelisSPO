DELETE FROM "HaDocumentTags" WHERE ("HaDocument" IN (SELECT "h"."Id" FROM "HaDocument" AS "h" WHERE (("h"."spo_type" = X'3AF75DBABDF44F6B85C00B7FE30EDB53') AND ("h"."Number" IS $p0))));
DELETE FROM "HaCreditNote" WHERE ("Id" IN (SELECT "h"."Id" FROM "HaDocument" AS "h" WHERE (("h"."spo_type" = X'3AF75DBABDF44F6B85C00B7FE30EDB53') AND ("h"."Number" IS $p0))));
DELETE FROM "HaDocument" WHERE (("spo_type" = X'3AF75DBABDF44F6B85C00B7FE30EDB53') AND ("Number" IS $p0))
