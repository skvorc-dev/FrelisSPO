UPDATE "Ledger" SET "Amount" = ("Amount" - @p0) WHERE "TenantId" = @p1 AND ("CompanyId" = ANY(@p2)) AND (("Amount" < @p3))
