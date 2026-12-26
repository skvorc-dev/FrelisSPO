UPDATE "GfOwned" SET "Name" = @p0 WHERE "TenantId" = @p1 AND "Id" = @p2 AND ("CompanyId" = ANY(@p3)) AND (("CreatedBy" IS NOT NULL AND "CreatedBy" = @p4))
