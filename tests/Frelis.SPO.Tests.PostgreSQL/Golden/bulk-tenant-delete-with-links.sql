DELETE FROM "LedgerTag" WHERE "TenantId" = @p0 AND (("Ledger" IN (SELECT "Id" FROM "Ledger" WHERE "TenantId" = @p1 AND (("Amount" IS NOT NULL AND "Amount" = @p2)))));
DELETE FROM "Ledger" WHERE "TenantId" = @p0 AND (("Amount" IS NOT NULL AND "Amount" = @p1))
