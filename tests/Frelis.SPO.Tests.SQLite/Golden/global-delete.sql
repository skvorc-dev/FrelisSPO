DELETE FROM "GfOwned" WHERE "TenantId" = $p0 AND "Id" = $p1 AND ("CompanyId" IN ($p2, $p3)) AND (("CreatedBy" IS NOT NULL AND "CreatedBy" = $p4))
