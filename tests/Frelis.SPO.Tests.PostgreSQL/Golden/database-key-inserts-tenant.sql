INSERT INTO "DkOrder" ("TenantId", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Code") VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9) RETURNING "Id"
INSERT INTO "DkLine" ("TenantId", "Order") VALUES (@p0, @p1) RETURNING "Id"
INSERT INTO "DkTag" ("TenantId", "Id") VALUES (@p0, @p1)
INSERT INTO "DkTicket" ("TenantId") VALUES (@p0) RETURNING "Id"
