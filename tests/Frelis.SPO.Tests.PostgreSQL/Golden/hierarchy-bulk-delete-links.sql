DELETE FROM "HaDocumentTags" WHERE ("HaDocument" IN (SELECT "h"."Id" FROM "HaDocument" AS "h" WHERE (("h"."spo_type" = '3af75dba-bdf4-4f6b-85c0-0b7fe30edb53'::uuid) AND ("h"."Number" IS NOT NULL AND "h"."Number" = @p0))));
DELETE FROM "HaCreditNote" WHERE ("Id" IN (SELECT "h"."Id" FROM "HaDocument" AS "h" WHERE (("h"."spo_type" = '3af75dba-bdf4-4f6b-85c0-0b7fe30edb53'::uuid) AND ("h"."Number" IS NOT NULL AND "h"."Number" = @p0))));
DELETE FROM "HaDocument" WHERE (("spo_type" = '3af75dba-bdf4-4f6b-85c0-0b7fe30edb53'::uuid) AND ("Number" IS NOT NULL AND "Number" = @p0))
