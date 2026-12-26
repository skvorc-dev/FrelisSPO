UPDATE "GfOwned" SET "Name" = $p0 WHERE "TenantId" = $p1 AND "Id" = $p2 AND ("CompanyId" IN ($p3, $p4)) AND (("CreatedBy" IS NOT NULL AND "CreatedBy" = $p5))
