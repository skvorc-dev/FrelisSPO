SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Title", "Amount" FROM "Invoice" WHERE ("Id" = ANY(@p0)) ORDER BY "Id" ASC
