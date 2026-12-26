SELECT "Id", "CustomerName", "DeliveryNote" FROM "SsInvoice" WHERE "TenantId" = $p0 AND (("Customer" IS NOT NULL AND "Customer" = $p1)) ORDER BY "Id" ASC NULLS FIRST
