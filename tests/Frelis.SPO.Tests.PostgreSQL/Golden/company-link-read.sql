SELECT "Ledger", "Tag", "CompanyId" FROM "LedgerTag" WHERE "TenantId" = @p0 AND ("CompanyId" = ANY(@p1)) AND (("Ledger" = ANY(@p2)))
