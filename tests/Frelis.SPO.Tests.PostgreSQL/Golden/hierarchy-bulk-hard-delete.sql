DELETE FROM "HsReview" WHERE ("Id" IN (SELECT "h"."Id" FROM "HsTask" AS "h" WHERE (("h"."spo_type" = '4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f807'::uuid) AND ("h"."Title" IS NOT NULL AND "h"."Title" = @p0))));
DELETE FROM "HsTask" WHERE (("spo_type" = '4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f807'::uuid) AND ("Title" IS NOT NULL AND "Title" = @p0))
