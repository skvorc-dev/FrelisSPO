-- VcAnyView
CREATE VIEW "v_VcAnyView" AS SELECT "t"."Id" AS "Id", "t"."TenantId" AS "TenantId", "t"."CompanyId" AS "CompanyId" FROM "VcParent" AS "t" WHERE ((EXISTS (SELECT 1 FROM "VcChild" AS "t_c1" WHERE ("t_c1"."Parent" = "t"."Id") AND "t_c1"."TenantId" = "t"."TenantId" AND (("t_c1"."IsDeleted" IS 0)) AND ("t_c1"."Amount" > 5)) AND ("t"."IsDeleted" IS 0)));
-- VcCountView
CREATE VIEW "v_VcCountView" AS SELECT "t"."Id" AS "Id", "t"."TenantId" AS "TenantId", "t"."CompanyId" AS "CompanyId" FROM "VcParent" AS "t" WHERE ((((SELECT COUNT(*) FROM "VcChild" AS "t_c1" WHERE ("t_c1"."Parent" = "t"."Id") AND "t_c1"."TenantId" = "t"."TenantId" AND (("t_c1"."IsDeleted" IS 0))) > 1) AND ("t"."IsDeleted" IS 0)));
-- VcSumView
CREATE VIEW "v_VcSumView" AS SELECT "t"."Id" AS "Id", "t"."TenantId" AS "TenantId", "t"."CompanyId" AS "CompanyId" FROM "VcParent" AS "t" WHERE (((COALESCE((SELECT SUM("t_c1"."Amount") FROM "VcChild" AS "t_c1" WHERE ("t_c1"."Parent" = "t"."Id") AND "t_c1"."TenantId" = "t"."TenantId" AND (("t_c1"."IsDeleted" IS 0))), 0) > 15) AND ("t"."IsDeleted" IS 0)));
-- VcTagView
CREATE VIEW "v_VcTagView" AS SELECT "t"."Id" AS "Id", "t"."TenantId" AS "TenantId", "t"."CompanyId" AS "CompanyId" FROM "VcParent" AS "t" WHERE ((EXISTS (SELECT 1 FROM "VcParentTags" AS "t_c1" INNER JOIN "VcTag" AS "t_c1_i" ON "t_c1_i"."Id" = "t_c1"."VcTag" WHERE ("t_c1"."VcParent" = "t"."Id") AND "t_c1"."TenantId" = "t"."TenantId" AND "t_c1"."TenantId" = "t_c1_i"."TenantId" AND (("t_c1_i"."IsDeleted" IS 0))) AND ("t"."IsDeleted" IS 0)));
-- VcRefView
CREATE VIEW "v_VcRefView" AS SELECT "t"."Id" AS "Id", "t_r1"."Version" AS "ParentKey", "t"."TenantId" AS "TenantId", "t"."CompanyId" AS "CompanyId", "t_r1"."CompanyId" AS "CompanyId_r1" FROM "VcChild" AS "t" LEFT JOIN "VcParent" AS "t_r1" ON "t"."Parent" = "t_r1"."Id" AND "t"."TenantId" = "t_r1"."TenantId" WHERE (("t"."IsDeleted" IS 0));
