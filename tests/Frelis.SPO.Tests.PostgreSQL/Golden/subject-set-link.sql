SELECT "Customer", "Tag" FROM "SsCustomerTag" WHERE "TenantId" = @p0 AND (("Customer" IS NOT NULL AND "Customer" = @p1)) ORDER BY "Customer" ASC, "Tag" ASC
