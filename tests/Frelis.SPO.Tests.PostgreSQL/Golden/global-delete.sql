DELETE FROM "GfOwned" WHERE "TenantId" = @p0 AND "Id" = @p1 AND ("CompanyId" = ANY(@p2)) AND (("CreatedBy" IS NOT DISTINCT FROM @p3))
